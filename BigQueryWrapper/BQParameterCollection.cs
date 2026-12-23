using System.Collections;
using System.Data.Common;
using Google.Cloud.BigQuery.V2;

namespace BigQueryWrapper;

/// <summary>The parameters of a <see cref="BQCommand"/>. Names match with or without the leading <c>@</c>, ignoring case, as in BigQuery.</summary>
public class BQParameterCollection : DbParameterCollection
{
    private readonly List<BQParameter> _items = [];

    /// <inheritdoc/>
    public override int Count => _items.Count;

    /// <inheritdoc/>
    public override object SyncRoot => ((ICollection)_items).SyncRoot;

    /// <summary>The parameter at a position.</summary>
    public new BQParameter this[int index]
    {
        get => _items[index];
        set => _items[index] = Cast(value);
    }

    /// <summary>The parameter with a name.</summary>
    public new BQParameter this[string parameterName]
    {
        get => (BQParameter)GetParameter(parameterName);
        set => SetParameter(parameterName, value);
    }

    /// <summary>Adds a parameter and returns it.</summary>
    public BQParameter Add(BQParameter parameter)
    {
        _items.Add(Cast(parameter));
        return parameter;
    }

    /// <summary>Adds a parameter whose type is inferred from the value, and returns it.</summary>
    public BQParameter AddWithValue(string name, object? value) => Add(new BQParameter(name, value));

    /// <inheritdoc/>
    public override int Add(object value)
    {
        _items.Add(Cast(value));
        return _items.Count - 1;
    }

    /// <inheritdoc/>
    public override void AddRange(Array values)
    {
        ArgumentNullException.ThrowIfNull(values);
        // Checked first, so that a wrong element does not leave half of the array added.
        _items.AddRange(values.Cast<object?>().Select(Cast).ToList());
    }

    /// <inheritdoc/>
    public override void Clear() => _items.Clear();

    /// <inheritdoc/>
    public override bool Contains(object value) => IndexOf(value) >= 0;

    /// <inheritdoc/>
    public override bool Contains(string value) => IndexOf(value) >= 0;

    /// <inheritdoc/>
    public override int IndexOf(object value) => value is BQParameter parameter ? _items.IndexOf(parameter) : -1;

    /// <inheritdoc/>
    public override int IndexOf(string parameterName)
    {
        var name = BQParameter.TrimPrefix(parameterName);
        return _items.FindIndex(p => string.Equals(BQParameter.TrimPrefix(p.ParameterName), name, StringComparison.OrdinalIgnoreCase));
    }

    /// <inheritdoc/>
    public override void Insert(int index, object value) => _items.Insert(index, Cast(value));

    /// <inheritdoc/>
    public override void Remove(object value) => _items.Remove(Cast(value));

    /// <inheritdoc/>
    public override void RemoveAt(int index) => _items.RemoveAt(index);

    /// <summary>Removes the parameter with a name; does nothing when there is none.</summary>
    public override void RemoveAt(string parameterName)
    {
        var index = IndexOf(parameterName);
        if (index >= 0)
            _items.RemoveAt(index);
    }

    /// <inheritdoc/>
    public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);

    /// <inheritdoc/>
    public override IEnumerator GetEnumerator() => _items.GetEnumerator();

    /// <inheritdoc/>
    protected override DbParameter GetParameter(int index) => _items[index];

    /// <inheritdoc/>
    protected override DbParameter GetParameter(string parameterName)
    {
        var index = IndexOf(parameterName);
        return index >= 0
            ? _items[index]
            : throw new ArgumentException($"There is no parameter named '{parameterName}'.", nameof(parameterName));
    }

    /// <inheritdoc/>
    protected override void SetParameter(int index, DbParameter value) => _items[index] = Cast(value);

    /// <summary>Replaces the parameter with a name, or adds it when there is none.</summary>
    protected override void SetParameter(string parameterName, DbParameter value)
    {
        var index = IndexOf(parameterName);
        if (index >= 0)
            _items[index] = Cast(value);
        else
            _items.Add(Cast(value));
    }

    internal List<BigQueryParameter> ToBigQueryParameters() => _items.ConvertAll(p => p.ToBigQueryParameter());

    private static BQParameter Cast(object? value) => value as BQParameter
        ?? throw new ArgumentException($"Only BQParameter objects can be used, not {value?.GetType().Name ?? "null"}.", nameof(value));
}
