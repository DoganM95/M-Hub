using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Xml.Linq;

namespace MCHub
{
    /// <summary>
    /// Shows a device drawing (Devices/&lt;id&gt;/*.svg) as WPF shapes.
    /// ponytail: reads only what CONTRIBUTING.md lists (path, circle, linearGradient, classes e1/e2 as shadows). Use a real SVG library if drawings ever need more.
    /// </summary>
    class SvgArt
    {
        public readonly Canvas Canvas = new Canvas();
        public readonly Dictionary<string, List<Shape>> Parts = new Dictionary<string, List<Shape>>();
        public readonly Dictionary<string, Point> Pins = new Dictionary<string, Point>();
        public readonly Rect Box;
        public readonly List<string> Skipped = new List<string>(); // elements this reader leaves out
        public readonly Matrix Turn = Matrix.Identity; // data-turn="90" on the svg element stands the drawing up, nose on top; Box and Pins are already turned

        static double N(string s) => double.Parse(s, CultureInfo.InvariantCulture);
        static GradientStop Stop(XElement x) { var c = (Color)ColorConverter.ConvertFromString(x.Attribute("stop-color").Value); c.A = (byte)(255 * N(x.Attribute("stop-opacity")?.Value ?? "1")); return new GradientStop(c, N(x.Attribute("offset").Value)); }

        public SvgArt(Device d, string file)
        {
            XElement root; using (var s = d.Open(file)) root = XElement.Load(s);
            var v = root.Attribute("viewBox").Value.Split(' ').Select(N).ToArray(); Box = new Rect(v[0], v[1], v[2], v[3]); if (root.Attribute("data-turn") != null) { Turn = new Matrix(0, 1, -1, 0, 0, 0); Box = Rect.Transform(Box, Turn); }
            var gradients = root.Descendants().Where(e => e.Name.LocalName == "linearGradient").ToDictionary(e => "url(#" + e.Attribute("id").Value + ")", e => (Brush)new LinearGradientBrush(
                new GradientStopCollection(e.Elements().Select(x => Stop(x))),
                new Point(N(e.Attribute("x1").Value), N(e.Attribute("y1").Value)), new Point(N(e.Attribute("x2").Value), N(e.Attribute("y2").Value))));
            Brush Paint(string p) => p == null || p == "none" ? null : gradients.TryGetValue(p, out var g) ? g : (Brush)new BrushConverter().ConvertFromString(p);

            foreach (var e in root.Elements())
            {
                string A(string n) => e.Attribute(n)?.Value; Geometry shape;
                if (e.Name.LocalName == "path") shape = Geometry.Parse("F1 " + A("d"));
                else if (e.Name.LocalName == "circle") shape = new EllipseGeometry(new Point(N(A("cx")), N(A("cy"))), N(A("r")), N(A("r")));
                else { if (!(e.Name.LocalName is "defs" or "style" or "title" or "desc" or "metadata")) Skipped.Add("<" + e.Name.LocalName + ">"); continue; }
                var p = new Path { Data = shape, Fill = Paint(A("fill")), Stroke = Paint(A("stroke")), StrokeThickness = N(A("stroke-width") ?? "1"), Opacity = N(A("opacity") ?? "1"), IsHitTestVisible = false };
                if (A("class") is string c) p.Effect = new DropShadowEffect { Direction = Turn.IsIdentity ? 270 : 0, ShadowDepth = c == "e2" ? 4 : 2, BlurRadius = c == "e2" ? 12 : 6, Opacity = 0.5, Color = Colors.Black };
                if (A("data-control") is string id)
                {
                    if (!Parts.TryGetValue(id, out var list)) Parts[id] = list = new List<Shape>(); list.Add(p); p.IsHitTestVisible = true;
                    if (A("data-pin") is string pin) { var xy = pin.Split(',').Select(N).ToArray(); Pins[id] = Turn.Transform(new Point(xy[0], xy[1])); }
                }
                Canvas.Children.Add(p);
            }
        }
    }
}
