using System;
using System.Linq;

namespace PadTuner
{
    // A starting point for one kind of game. To add another type, add one entry to All.
    // Dead zones, calibration, invert and button mappings are never changed: they belong to your controller and you.
    public class GameType
    {
        public string Id, Label, About;
        public double LeftCurve, LeftFull, RightCurve, RightFull, TriggerStart, TriggerFull;

        public static readonly GameType[] All =
        {
            new GameType { Id = "Story", Label = "Story", About = "Gentle movement and camera, and the full trigger range.",
                LeftCurve = 1.3, LeftFull = 0.98, RightCurve = 1.4, RightFull = 0.98, TriggerStart = 0.05, TriggerFull = 0.98 },
            new GameType { Id = "FPS", Label = "FPS shooting", About = "Full running speed sooner, finer aim near the middle, and triggers that fire early.",
                LeftCurve = 1.0, LeftFull = 0.9, RightCurve = 1.8, RightFull = 0.98, TriggerStart = 0.05, TriggerFull = 0.4 }
        };
        public static GameType Find(string id) { return All.FirstOrDefault(t => t.Id == id); }

        public void Apply(Profile p)
        {
            p.GameType = Id;
            p.Left.Curve = LeftCurve; p.Left.OuterZone = LeftFull; p.Left.AntiDeadZone = 0;
            p.Right.Curve = RightCurve; p.Right.OuterZone = RightFull; p.Right.AntiDeadZone = 0;
            foreach (var t in new[] { p.LeftTrigger, p.RightTrigger }) { t.Start = TriggerStart; t.End = TriggerFull; }
        }

        // False once you have adjusted something yourself.
        public bool Matches(Profile p)
        {
            return Same(p.Left.Curve, LeftCurve) && Same(p.Left.OuterZone, LeftFull) && Same(p.Left.AntiDeadZone, 0)
                && Same(p.Right.Curve, RightCurve) && Same(p.Right.OuterZone, RightFull) && Same(p.Right.AntiDeadZone, 0)
                && new[] { p.LeftTrigger, p.RightTrigger }.All(t => Same(t.Start, TriggerStart) && Same(t.End, TriggerFull));
        }
        static bool Same(double a, double b) { return Math.Abs(a - b) < 0.001; }
    }
}