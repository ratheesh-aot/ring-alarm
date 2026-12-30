using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;

class MakeIcon
{
    static void Main()
    {
        using (var image = new Bitmap(64,64))
        using (var g = Graphics.FromImage(image))
        using (var brush = new SolidBrush(Color.FromArgb(0,107,96)))
        using (var pen = new Pen(Color.White,5))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            pen.StartCap = pen.EndCap = LineCap.Round;
            g.FillEllipse(brush,1,1,62,62);
            g.DrawEllipse(pen,14,16,36,36);
            g.DrawLines(pen,new [] {new Point(32,23), new Point(32,34), new Point(40,38)});
            g.DrawLine(pen,12,16,19,11);
            g.DrawLine(pen,45,11,52,16);
            using (var icon = Icon.FromHandle(image.GetHicon()))
            using (var file = File.Create(".build/RingAlarm.ico")) icon.Save(file);
        }
    }
}
