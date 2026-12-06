using System.Collections.Concurrent;
using NetKitty.Core.Ffi;

namespace NetKitty.Tests;

sealed class MemorySecretStore : SecretStore
{
    public readonly ConcurrentDictionary<string, byte[]> Items = new();
    public byte[]? Get(string key) => Items.TryGetValue(key, out var v) ? v : null;
    public void Set(string key, byte[] value) => Items[key] = value;
    public void Delete(string key) => Items.TryRemove(key, out _);
}
