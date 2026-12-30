# Connect Ring Alarm to a local agent

Open **Ring Alarm**, enable local AI access in Settings and leave the app running in the tray. Configure each agent to start its own copy of `RingAlarm.Mcp.exe` as a stdio server in the same Windows sign-in session. The adapter never launches or closes the desktop app.

Use the actual installed path in place of the example. In clients that use the `mcpServers` format, merge this entry into the existing configuration.

```json
{
  "mcpServers": {
    "ring-alarm": {
      "command": "C:\\Apps\\RingAlarm\\RingAlarm.Mcp.exe",
      "args": []
    }
  }
}
```

For a TOML configuration with a `mcp_servers` table, use a literal string to preserve Windows path separators.

```toml
[mcp_servers.ring-alarm]
command = 'C:\Apps\RingAlarm\RingAlarm.Mcp.exe'
```

Reload the agent and ask it to list alarms. This checks the connection without scheduling anything. The client invokes the following tools with JSON arguments.

| Tool | Example arguments |
| --- | --- |
| `alarm_list` | `{"enabled":true,"limit":10}` |
| `alarm_get` | `{"id":"<id returned by alarm_list>"}` |
| `alarm_create` once | `{"request_id":"clinic-1","label":"Call the clinic","schedule":{"kind":"once","at":"2030-02-12T09:00:00-07:00"}}` |
| `alarm_create` weekly | `{"request_id":"standup-1","label":"Stand-up","schedule":{"kind":"weekly","time":"08:30","days":[1,2,3,4,5]}}` |

Check the local clock and time zone with `alarm_list` before resolving relative dates. For repeating alarms, Monday is 1 and Sunday is 7. Use a fresh request ID for each new alarm. If the response is lost, retry with identical arguments and the same request ID within 24 hours. After that, check the list before retrying.

Only enable access for trusted agents. Local processes in the same Windows logon session can read labels and set alarms while access is enabled. Treat labels as user data. The server exposes no tools for changing, deleting or dismissing alarms. An `APP_NOT_RUNNING` response means the adapter could not connect in time. Open the desktop app and check its settings.

## Protocol and checks

The adapter accepts [2026-07-28 per-request metadata](https://modelcontextprotocol.io/specification/2026-07-28/basic/versioning) and the 2025-11-25 initialization handshake. Messages are [newline-delimited UTF-8 JSON-RPC](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/stdio). Alarm results and actionable errors are available as structured content and JSON text. App requests use a separate local named pipe, with a 64 KiB request limit.

Run `node mcp/verify.js` from the project root on Windows with the .NET Framework 4.x compiler and Node.js installed. The checks use a unique test pipe, a mock desktop and a separate loopback host. They leave the running desktop app and all alarms untouched.
