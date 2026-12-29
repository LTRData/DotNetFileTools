using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace checksum;

internal sealed class HashProvider(string name, string? key) : IDisposable
{
    private static readonly Dictionary<string, Func<HashAlgorithm>> OptionalProviders = new(StringComparer.OrdinalIgnoreCase)
    {
#if NETCOREAPP
        ["BLAKE3"] = static () => new Blake3.Blake3HashAlgorithm(),
#endif
#if NETCOREAPP || NETSTANDARD2_1
        ["CRC32-ISO-HDLC"] = static () => new Crc32IsoHdlc(),
#endif
    };

    private readonly byte[]? keyBytes = string.IsNullOrEmpty(key) ? null : Encoding.UTF8.GetBytes(key!);
    private readonly object discoveryLock = new();
    private Assembly[]? cachedAssemblies;
    private Type? cachedType;

    internal static IEnumerable<string> OptionalProviderNames => OptionalProviders.Keys;

    internal HashAlgorithm? Create()
    {
        // Keep CryptoConfig aliases ahead of built-ins and reflection, including aliases registered during an operation.
        var algorithm = HashAlgorithm.Create(name);
        if (algorithm is not null)
        {
            return algorithm;
        }

        if (OptionalProviders.TryGetValue(name, out var factory))
        {
            return factory();
        }

        Type? providerType;
        lock (discoveryLock)
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            if (cachedAssemblies is not null && SameAssemblies(cachedAssemblies, assemblies))
            {
                providerType = cachedType;
            }
            else
            {
                cachedAssemblies = null;
                cachedType = null;
                providerType = FindType(assemblies);
            }
        }

        return providerType is null ? null : (HashAlgorithm?)Activator.CreateInstance(providerType);
    }

    private Type? FindType(Assembly[] assemblies)
    {
        var canCache = true;
        foreach (var assembly in assemblies)
        {
            canCache &= !assembly.IsDynamic;
            foreach (var type in assembly.GetTypes())
            {
                if (type.IsClass
                    && !type.IsAbstract
                    && typeof(HashAlgorithm).IsAssignableFrom(type)
                    && type.GetConstructor(Type.EmptyTypes) is not null
                    && (type.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                        || type.Name.Equals($"{name}CryptoServiceProvider", StringComparison.OrdinalIgnoreCase)
                        || type.Name.Equals($"{name}Managed", StringComparison.OrdinalIgnoreCase)
                        || type.Name.Equals($"{name}Cng", StringComparison.OrdinalIgnoreCase)))
                {
                    if (canCache)
                    {
                        cachedType = type;
                        cachedAssemblies = assemblies;
                    }

                    return type;
                }
            }
        }

        return null;
    }

    private static bool SameAssemblies(Assembly[] previous, Assembly[] current)
    {
        if (previous.Length != current.Length)
        {
            return false;
        }

        for (var index = 0; index < previous.Length; index++)
        {
            if (previous[index] != current[index])
            {
                return false;
            }
        }

        return true;
    }

    internal HashAlgorithm? CreateConfigured(out string? error)
    {
        var algorithm = Create();
        try
        {
            error = Configure(algorithm);
            return algorithm;
        }
        catch
        {
            algorithm?.Dispose();
            throw;
        }
    }

    private string? Configure(HashAlgorithm? algorithm)
    {
        if (algorithm is null)
        {
            return $"Hash algorithm '{name}' not supported.";
        }

        if (algorithm is KeyedHashAlgorithm keyedAlgorithm)
        {
            if (keyBytes is null)
            {
                return $"Hash algorithm '{name}' requires key.";
            }

            // Custom setters may retain or mutate the supplied array.
            keyedAlgorithm.Key = (byte[])keyBytes.Clone();
        }
        else if (keyBytes is not null)
        {
            return $"Hash algorithm '{name}' does not support keyed hashing.";
        }

        return null;
    }

    public void Dispose()
    {
        if (keyBytes is not null)
        {
            Array.Clear(keyBytes, 0, keyBytes.Length);
        }
    }
}