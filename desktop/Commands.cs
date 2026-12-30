using System;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using JsonObject = System.Collections.Generic.Dictionary<string, object>;

namespace RingAlarm
{
    // All command dispatch, receipt checks and state changes run on the UI thread.
    internal sealed partial class Controller
    {
        private readonly JavaScriptSerializer commandJson =
            new JavaScriptSerializer { RecursionLimit = 16, MaxJsonLength = 1048576 };

        private string CommandError(string error, string message)
        {
            return commandJson.Serialize(new { error, message });
        }

        public string Handle(string line)
        {
            JsonObject request;
            try
            {
                if (line == null || line.Length > 65536)
                    return CommandError("INVALID_ARGUMENT", "Send a request of at most 64 KiB.");
                request = commandJson.DeserializeObject(line) as JsonObject;
            }
            catch (Exception) { return CommandError("INVALID_ARGUMENT", "Send a valid JSON object."); }
            try
            {
                OnlyKeys(request, "tool", "arguments");
                string tool = ReadText(request, "tool");
                if (tool == "show") { ShowMain(); return "{}"; }
                if (!Options.Ai) return CommandError("AI_DISABLED", "Enable AI access in Ring Alarm settings.");
                LastConnection = DateTime.Now.ToString("g");
                var args = request.ContainsKey("arguments") ? request["arguments"] as JsonObject : new JsonObject();
                if (args == null) throw new FormatException("arguments must be an object.");
                switch (tool)
                {
                    case "alarm_create": return AgentCreate(args);
                    case "alarm_list": return AgentList(args);
                    case "alarm_get":
                        OnlyKeys(args, "id");
                        string id = ReadText(args, "id");
                        var alarm = Alarms.FirstOrDefault(a => a.Id == id);
                        return alarm == null
                            ? CommandError("NOT_FOUND", "No such alarm. Use alarm_list to check the ID.")
                            : commandJson.Serialize(AgentAlarm(alarm));
                    default: return CommandError("UNKNOWN_TOOL", "Use alarm_create, alarm_list or alarm_get.");
                }
            }
            catch (FormatException e) { return CommandError("INVALID_ARGUMENT", e.Message); }
            catch (Exception)
            {
                return CommandError("APP_ERROR", "Check Ring Alarm. Retry an uncertain create with the same request_id.");
            }
        }

        private static void OnlyKeys(JsonObject obj, params string[] allowed)
        {
            if (obj == null || obj.Keys.Any(key => !allowed.Contains(key)))
                throw new FormatException("Expected an object with only these fields: " + String.Join(", ", allowed) + ".");
        }

        private static string ReadText(JsonObject obj, string key)
        {
            object value;
            if (!obj.TryGetValue(key, out value) || String.IsNullOrWhiteSpace(value as string))
                throw new FormatException(key + " must be a nonblank string.");
            return (string)value;
        }

        private static string UtcText(DateTime value)
        {
            return value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
        }

        private static string LocalText(DateTime value)
        {
            return value.ToUniversalTime().ToLocalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);
        }

        private static object AgentSchedule(Alarm alarm)
        {
            if (alarm.Days == null || alarm.Days.Length == 0)
                return new { kind = "once", at = UtcText(alarm.Once) };
            return new { kind = "weekly", time = alarm.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture), days = alarm.Days };
        }

        private object AgentAlarm(Alarm alarm)
        {
            string warning = null;
            if (Options.Sound && !String.IsNullOrEmpty(Options.Endpoint) && !Devices.ContainsKey(Options.Endpoint))
                warning = Options.Fallback ? "Selected speakers unavailable. Windows default may play instead."
                    : "Selected speakers unavailable. Check the alarm output in Settings.";
            return new {
                id = alarm.Id, label = alarm.Label, enabled = alarm.Enabled,
                source = alarm.FromAgent ? "mcp" : "manual", state = alarm.State,
                schedule = AgentSchedule(alarm),
                next_local = alarm.Next.HasValue ? LocalText(alarm.Next.Value) : null,
                next_utc = alarm.Next.HasValue ? UtcText(alarm.Next.Value) : null,
                warning
            };
        }

        private string AgentList(JsonObject args)
        {
            OnlyKeys(args, "enabled", "limit", "cursor");
            int limit = 25, offset = 0;
            if (args.ContainsKey("limit") && (!(args["limit"] is int) ||
                (limit = (int)args["limit"]) < 1 || limit > 100))
                throw new FormatException("limit must be an integer from 1 to 100.");
            if (args.ContainsKey("cursor") && !Int32.TryParse(ReadText(args, "cursor"),
                NumberStyles.None, CultureInfo.InvariantCulture, out offset))
                throw new FormatException("Use the next_cursor string from alarm_list.");
            var items = Alarms.AsEnumerable();
            if (args.ContainsKey("enabled"))
            {
                if (!(args["enabled"] is bool)) throw new FormatException("enabled must be true or false.");
                items = items.Where(a => a.Enabled == (bool)args["enabled"]);
            }
            var page = items.OrderBy(a => a.Next.HasValue ? a.Next.Value.ToUniversalTime() : DateTime.MaxValue)
                .ThenBy(a => a.Id, StringComparer.Ordinal).Skip(offset).Take(limit + 1).ToArray();
            return commandJson.Serialize(new {
                local_time = LocalText(DateTime.UtcNow), time_zone = TimeZoneInfo.Local.Id,
                alarms = page.Take(limit).Select(AgentAlarm).ToArray(),
                next_cursor = page.Length > limit ? (offset + limit).ToString(CultureInfo.InvariantCulture) : null
            });
        }

        private string AgentCreate(JsonObject args)
        {
            OnlyKeys(args, "request_id", "label", "schedule");
            string requestId = ReadText(args, "request_id");
            if (requestId.Length > 128) throw new FormatException("request_id cannot exceed 128 characters.");
            string label = args.ContainsKey("label") ? args["label"] as string : "";
            if (label == null || label.Length > 120 || label.Any(Char.IsControl))
                throw new FormatException("Use a label of up to 120 characters without control characters.");
            label = label.Trim();
            if (!args.ContainsKey("schedule") || !(args["schedule"] is JsonObject))
                throw new FormatException("Include a schedule object.");
            var schedule = (JsonObject)args["schedule"];
            var alarm = new Alarm { Enabled = true, FromAgent = true, Label = label, Days = new int[0] };
            switch (ReadText(schedule, "kind"))
            {
                case "once":
                    OnlyKeys(schedule, "kind", "at");
                    DateTimeOffset instant;
                    string at = ReadText(schedule, "at");
                    if (at.EndsWith("Z", StringComparison.Ordinal)) at = at.Substring(0, at.Length - 1) + "+00:00";
                    if (!DateTimeOffset.TryParseExact(at, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out instant))
                        throw new FormatException("Use a timestamp with seconds and an offset, such as 2028-01-02T09:00:00-07:00.");
                    alarm.Once = instant.UtcDateTime;
                    alarm.Time = alarm.Once.ToLocalTime().TimeOfDay;
                    break;
                case "weekly":
                    OnlyKeys(schedule, "kind", "time", "days");
                    TimeSpan time;
                    if (!TimeSpan.TryParseExact(ReadText(schedule, "time"), @"hh\:mm", CultureInfo.InvariantCulture, out time))
                        throw new FormatException("Use local 24-hour HH:mm for time.");
                    var days = schedule.ContainsKey("days") ? schedule["days"] as object[] : null;
                    if (days == null || days.Length < 1 || days.Length > 7 ||
                        days.Any(d => !(d is int) || (int)d < 1 || (int)d > 7) || days.Distinct().Count() != days.Length)
                        throw new FormatException("Use unique weekday numbers from Monday (1) through Sunday (7).");
                    alarm.Days = days.Cast<int>().OrderBy(d => d).ToArray();
                    alarm.Time = time;
                    break;
                default: throw new FormatException("schedule.kind must be once or weekly.");
            }

            // A retry might arrive after the original alarm fired or was deleted.
            string normalized = commandJson.Serialize(new { label, schedule = AgentSchedule(alarm) });
            try
            {
                string saved = GetReceipt(requestId, normalized);
                if (saved != null) return saved;
            }
            catch (InvalidOperationException)
            {
                return CommandError("REQUEST_CONFLICT", "This request_id belongs to different arguments. Use a new ID.");
            }
            if (alarm.Days.Length == 0 && alarm.Once <= DateTime.UtcNow)
                throw new FormatException("Choose a future instant. Use alarm_list to check the clock.");
            try
            {
                CreateFromAgent(alarm, requestId, normalized, a => commandJson.Serialize(AgentAlarm(a)));
                return GetReceipt(requestId, normalized) ?? CommandError("SAVE_FAILED", "Retry with the same request_id.");
            }
            catch (ArgumentException)
            {
                return CommandError("INVALID_ARGUMENT", "Check the label and choose a future alarm time.");
            }
            catch (Exception)
            {
                return CommandError("SAVE_FAILED", "Check Ring Alarm for a storage or scheduling issue. Retry with the same request_id.");
            }
        }
    }
}
