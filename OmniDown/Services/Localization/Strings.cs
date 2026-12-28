using Microsoft.Windows.ApplicationModel.Resources;
using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace OmniDown.Services.Localization;

public static class Strings
{
    private static readonly ResourceLoader ResourceLoader = new();
    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.Ordinal);

    public static string Get(string key)
    {
        return Cache.GetOrAdd(key, static k =>
        {
            string value = GetStringOrEmpty(k);
            if (string.IsNullOrEmpty(value) && k.Contains('.'))
            {
                value = GetStringOrEmpty(k.Replace('.', '/'));
            }

            return string.IsNullOrEmpty(value) ? k : value;
        });
    }

    public static string Format(string key, params object[] args)
    {
        return string.Format(Get(key), args);
    }

    private static string GetStringOrEmpty(string key)
    {
        try
        {
            return ResourceLoader.GetString(key);
        }
        catch (COMException)
        {
            return string.Empty;
        }
    }
}
