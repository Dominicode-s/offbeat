using System.Collections.Generic;

namespace Offbeat.Game.Online
{
    /// <summary>Somewhere safe for secrets (the session token): Windows Credential Manager on the desktop.</summary>
    public interface ICredentialStore
    {
        string? Read(string key);

        void Write(string key, string secret);

        void Delete(string key);
    }

    /// <summary>Secrets kept only while the game runs: for tests, and where there's no credential store.</summary>
    public sealed class MemoryCredentialStore : ICredentialStore
    {
        private readonly Dictionary<string, string> secrets = new Dictionary<string, string>();

        public string? Read(string key) => secrets.GetValueOrDefault(key);

        public void Write(string key, string secret) => secrets[key] = secret;

        public void Delete(string key) => secrets.Remove(key);
    }
}
