namespace Statsarr.Services;

/// <summary>Which settings tabs have changes that aren't saved.</summary>
public sealed class UnsavedTabs(Action changed)
{
    private readonly Dictionary<object, string> _tabs = [];

    public bool Any => _tabs.Count > 0;
    public bool Has(string tab) => _tabs.ContainsValue(tab);

    public void Set(object form, string tab, bool unsaved)
    {
        if (unsaved ? _tabs.TryAdd(form, tab) : _tabs.Remove(form)) changed();
    }
}
