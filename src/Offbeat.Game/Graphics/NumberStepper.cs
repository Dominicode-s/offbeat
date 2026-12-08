using System;
using System.Globalization;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Sprites;

namespace Offbeat.Game.Graphics
{
    /// <summary>A number with − and + either side, in steps, kept within a range.</summary>
    public partial class NumberStepper : CompositeDrawable
    {
        private readonly double min, max, step;
        private readonly string unit;
        private readonly SpriteText text;
        private double current;

        public NumberStepper(double value, double min, double max, double step, string unit = "")
        {
            if (!(min <= max) || !(step > 0))
                throw new ArgumentException("Bad range or step.");

            this.min = min;
            this.max = max;
            this.step = step;
            this.unit = unit;

            AutoSizeAxes = Axes.Both;

            text = new SpriteText { Font = OffbeatFont.Mono(OffbeatFont.BODY), Colour = OffbeatColours.PAPER };
            InternalChild = new StepperBox(text, () => Current -= this.step, () => Current += this.step);

            current = Math.Clamp(value, min, max);
            show();
        }

        public event Action<double>? Changed;

        public double Current
        {
            get => current;
            set
            {
                double clamped = Math.Clamp(value, min, max);
                if (clamped == current)
                    return;

                current = clamped;
                show();
                Changed?.Invoke(current);
            }
        }

        private void show()
        {
            string number = current.ToString("0.##", CultureInfo.InvariantCulture);
            text.Text = unit.Length > 0 ? $"{number} {unit}" : number;
        }
    }
}
