using ManagedBass;
using Offbeat.Game.Store;

namespace Offbeat.Game.Audio
{
    /// <summary>
    /// Identifies the physical audio output in use, so an offset can be tied to it and the player reminded to re-test
    /// when it changes. Offsets differ between outputs (wired vs wireless, onboard vs USB).
    /// </summary>
    public static class AudioOutputIdentity
    {
        private const string default_device = "Default";

        /// <summary>
        /// The output osu-framework is playing through. <paramref name="frameworkDevice"/> is its selected device
        /// (<c>AudioManager.AudioDevice</c>); empty means the system default, which is resolved to the real device behind it.
        /// </summary>
        /// <returns>Null if it can't be determined (e.g. no audio).</returns>
        public static AudioDeviceIdentity? Current(string? frameworkDevice)
        {
            bool followDefault = string.IsNullOrEmpty(frameworkDevice) || frameworkDevice == default_device;

            for (int i = 1; Bass.GetDeviceInfo(i, out var info); i++)
            {
                if (!info.IsEnabled || info.Name == default_device)
                    continue;

                bool match = followDefault ? info.IsDefault : info.Name == frameworkDevice;
                if (match)
                {
                    // For WASAPI devices BASS's driver string is the Windows endpoint ID: stable across renames and reboots.
                    return new AudioDeviceIdentity(string.IsNullOrEmpty(info.Driver) ? null : info.Driver, info.Name);
                }
            }

            return null;
        }
    }
}
