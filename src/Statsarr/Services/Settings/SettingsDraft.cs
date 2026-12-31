using System.Reflection;
using Statsarr.Data;

namespace Statsarr.Services;

/// <summary>The settings as they are typed, next to what is saved. Each card saves only its own fields.</summary>
public sealed class SettingsDraft(AppConfig values, AppConfig saved)
{
    /// <summary>What the forms edit.</summary>
    public AppConfig Values { get; } = values;
    public AppConfig Saved { get; private set; } = saved;

    public static async Task<SettingsDraft> LoadAsync(IAppConfigService service) =>
        new(await service.GetConfigAsync(), await service.GetConfigAsync());

    public bool IsDirty(params string[] fields) => fields.Any(f => !Same(Values, Saved, Property(f)));

    public void Discard(params string[] fields)
    {
        foreach (var property in fields.Select(Property)) property.SetValue(Values, property.GetValue(Saved));
    }

    public async Task SaveAsync(IAppConfigService service, params string[] fields)
    {
        await service.UpdateConfigAsync(Values, fields);
        await ReloadAsync(service, fields);
    }

    /// <summary>Reads what is saved, such as the date of the last sync. What is typed and not saved stays.</summary>
    public async Task ReloadAsync(IAppConfigService service, params string[] saved)
    {
        var stored = await service.GetConfigAsync();
        foreach (var property in typeof(AppConfig).GetProperties().Where(p => p.CanWrite))
            if (saved.Contains(property.Name) || Same(Values, Saved, property)) property.SetValue(Values, property.GetValue(stored));
        Saved = stored;
    }

    /// <summary>Whether two versions of a form have the same text in every field.</summary>
    public static bool Same<T>(T a, T b) where T : class =>
        typeof(T).GetProperties().Where(p => p.CanWrite && p.PropertyType == typeof(string)).All(p => Same(a, b, p));

    // A field that was emptied is the same as one that was never filled in.
    private static bool Same(object a, object b, PropertyInfo property) =>
        property.PropertyType == typeof(string)
            ? ((string?)property.GetValue(a) ?? "") == ((string?)property.GetValue(b) ?? "")
            : Equals(property.GetValue(a), property.GetValue(b));

    private static PropertyInfo Property(string name) =>
        typeof(AppConfig).GetProperty(name) ?? throw new ArgumentException($"There is no setting {name}.", nameof(name));
}
