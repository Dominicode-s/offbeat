using System;

namespace Offbeat.Game.Reminders
{
    /// <summary>The notification-area (tray) icon, where the platform has one. Its events may arrive on any thread.</summary>
    public interface ITray
    {
        /// <summary>The player clicked the icon or a notification, or chose Open.</summary>
        event Action? OpenRequested;

        /// <summary>The player chose Quit from the icon's menu.</summary>
        event Action? QuitRequested;

        /// <summary>Shows a notification (a Windows toast) from the icon.</summary>
        void Notify(string title, string text);
    }
}
