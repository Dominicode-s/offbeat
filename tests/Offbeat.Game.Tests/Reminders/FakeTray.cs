using System;
using System.Collections.Generic;
using Offbeat.Game.Reminders;

namespace Offbeat.Game.Tests.Reminders
{
    /// <summary>A tray that records notifications instead of showing them.</summary>
    public sealed class FakeTray : ITray
    {
        public List<(string Title, string Text)> Sent { get; } = new List<(string, string)>();

        public event Action? OpenRequested
        {
            add { }
            remove { }
        }

        public event Action? QuitRequested
        {
            add { }
            remove { }
        }

        public bool IsShown => true;

        public void Notify(string title, string text) => Sent.Add((title, text));
    }
}
