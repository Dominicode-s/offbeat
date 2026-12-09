using System;
using Offbeat.Core.Drills;
using Offbeat.Game.Graphics;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osuTK;

namespace Offbeat.Game.Drills
{
    /// <summary>
    /// The notes, scrolling right to left onto a hit line. A note expecting the first key is filled, the second key a
    /// ring; either-key notes are filled. Judged notes leave the lane, with a short judgement below the line.
    /// </summary>
    public partial class DrillLane : CompositeDrawable
    {
        /// <summary>How far ahead notes are shown.</summary>
        public const double PREVIEW_MS = 1000;

        public const float HEIGHT = 120;

        private const int pool_size = 64;
        private const float note_size = 28;
        private const float hit_line_x = 0.15f;

        private readonly Container notes;
        private readonly Container[] pool = new Container[pool_size];
        private readonly SpriteText judgementText;
        private int lastShownJudgement = -1;

        public DrillLane()
        {
            RelativeSizeAxes = Axes.X;
            Height = HEIGHT;

            InternalChildren = new Drawable[]
            {
                new Box { RelativeSizeAxes = Axes.X, Height = 1, Anchor = Anchor.CentreLeft, Origin = Anchor.CentreLeft, Colour = OffbeatColours.RULE },
                new Box
                {
                    RelativePositionAxes = Axes.X,
                    X = hit_line_x,
                    Width = 2,
                    Height = note_size + 16,
                    Anchor = Anchor.CentreLeft,
                    Origin = Anchor.Centre,
                    Colour = OffbeatColours.MUTED,
                },
                notes = new Container { RelativeSizeAxes = Axes.Both },
                judgementText = new SpriteText
                {
                    RelativePositionAxes = Axes.X,
                    X = hit_line_x,
                    Y = note_size,
                    Anchor = Anchor.CentreLeft,
                    Origin = Anchor.TopCentre,
                    Font = OffbeatFont.Mono(OffbeatFont.BODY),
                    Alpha = 0,
                },
            };

            for (int i = 0; i < pool_size; i++)
            {
                notes.Add(pool[i] = new Container
                {
                    Size = new Vector2(note_size),
                    Anchor = Anchor.CentreLeft,
                    Origin = Anchor.Centre,
                    Masking = true,
                    CornerRadius = note_size / 2,
                    BorderColour = OffbeatColours.PAPER,
                    Alpha = 0,
                    Child = new Box { RelativeSizeAxes = Axes.Both, Colour = OffbeatColours.PAPER },
                });
            }
        }

        /// <summary>How many notes are drawn right now (for tests).</summary>
        public int VisibleNotes { get; private set; }

        /// <summary>Draws the notes for chart time <paramref name="nowNanos"/>.</summary>
        public void Show(DrillChart chart, DrillJudge judge, long nowNanos)
        {
            float hitX = DrawWidth * hit_line_x;
            float pxPerMs = DrawWidth * (1 - hit_line_x) / (float)PREVIEW_MS;
            int used = 0;

            // Judgements are in note order, so every note before the count is judged and off the lane.
            for (int i = judge.Judgements.Count; i < chart.Notes.Count && used < pool_size; i++)
            {
                var note = chart.Notes[i];

                // Missed but not judged until the next tap: already off the lane, and mustn't use up the pool.
                if (!judge.Windows.CanBeHit(nowNanos - note.TimeNanos))
                    continue;

                double aheadMs = (note.TimeNanos - nowNanos) / 1e6;
                if (aheadMs > PREVIEW_MS)
                    break;

                var circle = pool[used++];
                circle.X = hitX + (float)aheadMs * pxPerMs;
                circle.Alpha = aheadMs < 0 ? (float)Math.Max(0.3, 1 + aheadMs / 150) : 1; // fading once it's passed the line
                bool ring = note.Key == KeyRole.Secondary;
                circle.BorderThickness = ring ? 3 : 0;
                circle.Child.Alpha = ring ? 0 : 1;
            }

            for (int i = used; i < pool_size; i++)
                pool[i].Alpha = 0;

            VisibleNotes = used;

            if (judge.Judgements.Count - 1 > lastShownJudgement)
            {
                lastShownJudgement = judge.Judgements.Count - 1;
                showJudgement(judge.Judgements[lastShownJudgement]);
            }
        }

        /// <summary>Clears the lane for a new chart.</summary>
        public void Reset()
        {
            lastShownJudgement = -1;
            judgementText.Alpha = 0;
            foreach (var c in pool)
                c.Alpha = 0;
            VisibleNotes = 0;
        }

        private void showJudgement(Judgement j)
        {
            (string text, var colour) = j.Result switch
            {
                HitResult.Great => ("300", OffbeatColours.HIT_300),
                HitResult.Ok => ("100", OffbeatColours.HIT_100),
                HitResult.Meh => ("50", OffbeatColours.HIT_50),
                _ => (j.WrongKey ? "wrong key" : "miss", OffbeatColours.MISS),
            };

            judgementText.Text = text;
            judgementText.Colour = colour;
            judgementText.FadeInFromZero(30).Then().Delay(200).FadeOut(150);
        }
    }
}
