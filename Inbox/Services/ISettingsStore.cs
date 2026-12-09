using Windows.Storage;

namespace Inbox.Services;

public interface ISettingsStore
{
    T Load<T>(string key, T fallback);
    void Save<T>(string key, T value);
}

public sealed class LocalSettingsStore : ISettingsStore
{
    public T Load<T>(string key, T fallback)
    {
        try
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            if (values.TryGetValue(key, out var raw))
            {
                if (typeof(T).IsEnum && raw is int intVal && Enum.IsDefined(typeof(T), intVal))
                {
                    return (T)Enum.ToObject(typeof(T), intVal);
                }

                if (raw is T typed)
                {
                    return typed;
                }
            }
        }
        catch
        {
            // Ignore when running without package identity.
        }

        return fallback;
    }

    public void Save<T>(string key, T value)
    {
        try
        {
            ApplicationData.Current.LocalSettings.Values[key] =
                value is Enum ? Convert.ToInt32(value) : value;
        }
        catch
        {
            // Ignore when running without package identity.
        }
    }
}
