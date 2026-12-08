using System.Collections.Generic;
using ManagedBass;
using Offbeat.Game.Store;

namespace Offbeat.Game.Audio
{
    /// <summary>An output device as BASS lists it.</summary>
    /// <param name="Name">Its name.</param>
    /// <param name="Driver">On Windows Vista and later, the endpoint ID: stable across renames and reboots.</param>
    /// <param name="IsEnabled">Present and usable (false when unplugged or disabled).</param>
    /// <param name="IsDefault">The system default output.</param>
    public readonly record struct OutputDevice(string Name, string? Driver, bool IsEnabled, bool IsDefault);

    /// <summary>
    /// Identifies the physical audio output in use, so an offset can be tied to it and the player reminded to re-test
    /// when it changes. Offsets differ between outputs (wired vs wireless, onboard vs USB).
    /// </summary>
    public static class AudioOutputIdentity
    {
        /// <summary>BASS's own entry that follows the system default (osu-framework turns it on): not a physical device.</summary>
        public const string DEFAULT_DEVICE = "Default";

        /// <summary>The output osu-framework is playing through, from BASS's device list.</summary>
        /// <param name="frameworkDevice">The framework's selected device (<c>AudioManager.AudioDevice</c>); empty for the default.</param>
        /// <returns>Null if it can't be determined (e.g. no audio).</returns>
        public static AudioDeviceIdentity? Current(string? frameworkDevice)
        {
            var devices = new List<OutputDevice>();
            for (int i = 1; Bass.GetDeviceInfo(i, out var info); i++)
                devices.Add(new OutputDevice(info.Name, info.Driver, info.IsEnabled, info.IsDefault));

            return Resolve(frameworkDevice, devices);
        }

        /// <summary>
        /// Which of <paramref name="devices"/> is playing. The same rule as the framework and the metronome: the named
        /// device if it's present and enabled, otherwise (including when it's been unplugged) the system default.
        /// </summary>
        public static AudioDeviceIdentity? Resolve(string? frameworkDevice, IEnumerable<OutputDevice> devices)
        {
            bool named = !string.IsNullOrEmpty(frameworkDevice) && frameworkDevice != DEFAULT_DEVICE;
            OutputDevice? systemDefault = null;

            foreach (var device in devices)
            {
                if (!device.IsEnabled || device.Name == DEFAULT_DEVICE)
                    continue;

                if (named && device.Name == frameworkDevice)
                    return identify(device);

                if (device.IsDefault)
                    systemDefault ??= device;
            }

            return systemDefault is OutputDevice d ? identify(d) : null;
        }

        private static AudioDeviceIdentity identify(OutputDevice device) =>
            new AudioDeviceIdentity(string.IsNullOrEmpty(device.Driver) ? null : device.Driver, device.Name);
    }
}
