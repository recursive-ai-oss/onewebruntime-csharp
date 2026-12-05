using System;

namespace RecursiveAI.OneWebRuntime;

/// <summary>What every <c>Union</c> type offers without naming its member types: the value it holds. Lets a host marshal a union argument without reflection.</summary>
public interface IUnionValue
{
    /// <summary>The held value as an object (null for a default union or a null member).</summary>
    object? Value { get; }

    /// <summary>
    /// Makes a union of this type from a script value: the first member type the converter accepts holds it. Called on the default value of the
    /// union type, so a host can convert into a union type it only knows as a type argument, without reflection.
    /// </summary>
    /// <param name="converter">Converts the script value to one member type.</param>
    /// <param name="raw">The script value.</param>
    /// <returns>The union as a boxed value, or null when no member accepts the value.</returns>
    object? FromScript(IUnionConverter converter, object? raw);
}

/// <summary>Converts a script value to a C# type, for <see cref="IUnionValue.FromScript"/>.</summary>
public interface IUnionConverter
{
    /// <summary>Converts <paramref name="raw"/> to <typeparamref name="T"/>; false when it cannot be.</summary>
    /// <typeparam name="T">The member type.</typeparam>
    /// <param name="raw">The script value.</param>
    /// <param name="value">The converted value.</param>
    bool TryConvert<T>(object? raw, out T value);
}

/// <summary>
/// A Web IDL union of 2 types (Web IDL "union types"): holds exactly one value, of one of the member types, and says which. Members that map to
/// the same C# type are collapsed before the union is formed, so the type arguments are distinct.
/// </summary>
/// <remarks>Immutable value type. Create one with the constructor that takes the member type.</remarks>
public readonly struct Union<T1, T2> : IEquatable<Union<T1, T2>>, IUnionValue
{
    private readonly object? _value;
    private readonly int _index;

    /// <summary>Creates a union holding a <typeparamref name="T1"/>.</summary>
    public Union(T1 value)
    {
        _index = 1;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T2"/>.</summary>
    public Union(T2 value)
    {
        _index = 2;
        _value = value;
    }

    /// <summary>Converts a <typeparamref name="T1"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2>(T1 value) => new(value);

    /// <summary>Converts a <typeparamref name="T2"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2>(T2 value) => new(value);

    /// <summary>The one-based position of the member type that holds the value, or 0 for a default union.</summary>
    public int Index => _index;

    /// <summary>The held value as an object (null for a nullable member that holds null, and for a default union).</summary>
    public object? Value => _value;

    /// <summary>True when the union holds a <typeparamref name="T1"/>.</summary>
    public bool Is1 => _index == 1;

    /// <summary>Returns the held <typeparamref name="T1"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T1 As1() => _index == 1 ? (T1)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 1.");

    /// <summary>True when the union holds a <typeparamref name="T2"/>.</summary>
    public bool Is2 => _index == 2;

    /// <summary>Returns the held <typeparamref name="T2"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T2 As2() => _index == 2 ? (T2)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 2.");

    /// <inheritdoc />
    object? IUnionValue.FromScript(IUnionConverter converter, object? raw)
    {
        if (converter.TryConvert<T1>(raw, out T1 v1))
        {
            return new Union<T1, T2>(v1);
        }

        if (converter.TryConvert<T2>(raw, out T2 v2))
        {
            return new Union<T1, T2>(v2);
        }

        return null;
    }

    /// <inheritdoc />
    public bool Equals(Union<T1, T2> other) => _index == other._index && Equals(_value, other._value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Union<T1, T2> u && Equals(u);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_index, _value);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator ==(Union<T1, T2> left, Union<T1, T2> right) => left.Equals(right);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator !=(Union<T1, T2> left, Union<T1, T2> right) => !left.Equals(right);
}

/// <summary>
/// A Web IDL union of 3 types (Web IDL "union types"): holds exactly one value, of one of the member types, and says which. Members that map to
/// the same C# type are collapsed before the union is formed, so the type arguments are distinct.
/// </summary>
/// <remarks>Immutable value type. Create one with the constructor that takes the member type.</remarks>
public readonly struct Union<T1, T2, T3> : IEquatable<Union<T1, T2, T3>>, IUnionValue
{
    private readonly object? _value;
    private readonly int _index;

    /// <summary>Creates a union holding a <typeparamref name="T1"/>.</summary>
    public Union(T1 value)
    {
        _index = 1;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T2"/>.</summary>
    public Union(T2 value)
    {
        _index = 2;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T3"/>.</summary>
    public Union(T3 value)
    {
        _index = 3;
        _value = value;
    }

    /// <summary>Converts a <typeparamref name="T1"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3>(T1 value) => new(value);

    /// <summary>Converts a <typeparamref name="T2"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3>(T2 value) => new(value);

    /// <summary>Converts a <typeparamref name="T3"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3>(T3 value) => new(value);

    /// <summary>The one-based position of the member type that holds the value, or 0 for a default union.</summary>
    public int Index => _index;

    /// <summary>The held value as an object (null for a nullable member that holds null, and for a default union).</summary>
    public object? Value => _value;

    /// <summary>True when the union holds a <typeparamref name="T1"/>.</summary>
    public bool Is1 => _index == 1;

    /// <summary>Returns the held <typeparamref name="T1"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T1 As1() => _index == 1 ? (T1)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 1.");

    /// <summary>True when the union holds a <typeparamref name="T2"/>.</summary>
    public bool Is2 => _index == 2;

    /// <summary>Returns the held <typeparamref name="T2"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T2 As2() => _index == 2 ? (T2)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 2.");

    /// <summary>True when the union holds a <typeparamref name="T3"/>.</summary>
    public bool Is3 => _index == 3;

    /// <summary>Returns the held <typeparamref name="T3"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T3 As3() => _index == 3 ? (T3)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 3.");

    /// <inheritdoc />
    object? IUnionValue.FromScript(IUnionConverter converter, object? raw)
    {
        if (converter.TryConvert<T1>(raw, out T1 v1))
        {
            return new Union<T1, T2, T3>(v1);
        }

        if (converter.TryConvert<T2>(raw, out T2 v2))
        {
            return new Union<T1, T2, T3>(v2);
        }

        if (converter.TryConvert<T3>(raw, out T3 v3))
        {
            return new Union<T1, T2, T3>(v3);
        }

        return null;
    }

    /// <inheritdoc />
    public bool Equals(Union<T1, T2, T3> other) => _index == other._index && Equals(_value, other._value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Union<T1, T2, T3> u && Equals(u);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_index, _value);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator ==(Union<T1, T2, T3> left, Union<T1, T2, T3> right) => left.Equals(right);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator !=(Union<T1, T2, T3> left, Union<T1, T2, T3> right) => !left.Equals(right);
}

/// <summary>
/// A Web IDL union of 4 types (Web IDL "union types"): holds exactly one value, of one of the member types, and says which. Members that map to
/// the same C# type are collapsed before the union is formed, so the type arguments are distinct.
/// </summary>
/// <remarks>Immutable value type. Create one with the constructor that takes the member type.</remarks>
public readonly struct Union<T1, T2, T3, T4> : IEquatable<Union<T1, T2, T3, T4>>, IUnionValue
{
    private readonly object? _value;
    private readonly int _index;

    /// <summary>Creates a union holding a <typeparamref name="T1"/>.</summary>
    public Union(T1 value)
    {
        _index = 1;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T2"/>.</summary>
    public Union(T2 value)
    {
        _index = 2;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T3"/>.</summary>
    public Union(T3 value)
    {
        _index = 3;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T4"/>.</summary>
    public Union(T4 value)
    {
        _index = 4;
        _value = value;
    }

    /// <summary>Converts a <typeparamref name="T1"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4>(T1 value) => new(value);

    /// <summary>Converts a <typeparamref name="T2"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4>(T2 value) => new(value);

    /// <summary>Converts a <typeparamref name="T3"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4>(T3 value) => new(value);

    /// <summary>Converts a <typeparamref name="T4"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4>(T4 value) => new(value);

    /// <summary>The one-based position of the member type that holds the value, or 0 for a default union.</summary>
    public int Index => _index;

    /// <summary>The held value as an object (null for a nullable member that holds null, and for a default union).</summary>
    public object? Value => _value;

    /// <summary>True when the union holds a <typeparamref name="T1"/>.</summary>
    public bool Is1 => _index == 1;

    /// <summary>Returns the held <typeparamref name="T1"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T1 As1() => _index == 1 ? (T1)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 1.");

    /// <summary>True when the union holds a <typeparamref name="T2"/>.</summary>
    public bool Is2 => _index == 2;

    /// <summary>Returns the held <typeparamref name="T2"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T2 As2() => _index == 2 ? (T2)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 2.");

    /// <summary>True when the union holds a <typeparamref name="T3"/>.</summary>
    public bool Is3 => _index == 3;

    /// <summary>Returns the held <typeparamref name="T3"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T3 As3() => _index == 3 ? (T3)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 3.");

    /// <summary>True when the union holds a <typeparamref name="T4"/>.</summary>
    public bool Is4 => _index == 4;

    /// <summary>Returns the held <typeparamref name="T4"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T4 As4() => _index == 4 ? (T4)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 4.");

    /// <inheritdoc />
    object? IUnionValue.FromScript(IUnionConverter converter, object? raw)
    {
        if (converter.TryConvert<T1>(raw, out T1 v1))
        {
            return new Union<T1, T2, T3, T4>(v1);
        }

        if (converter.TryConvert<T2>(raw, out T2 v2))
        {
            return new Union<T1, T2, T3, T4>(v2);
        }

        if (converter.TryConvert<T3>(raw, out T3 v3))
        {
            return new Union<T1, T2, T3, T4>(v3);
        }

        if (converter.TryConvert<T4>(raw, out T4 v4))
        {
            return new Union<T1, T2, T3, T4>(v4);
        }

        return null;
    }

    /// <inheritdoc />
    public bool Equals(Union<T1, T2, T3, T4> other) => _index == other._index && Equals(_value, other._value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Union<T1, T2, T3, T4> u && Equals(u);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_index, _value);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator ==(Union<T1, T2, T3, T4> left, Union<T1, T2, T3, T4> right) => left.Equals(right);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator !=(Union<T1, T2, T3, T4> left, Union<T1, T2, T3, T4> right) => !left.Equals(right);
}

/// <summary>
/// A Web IDL union of 5 types (Web IDL "union types"): holds exactly one value, of one of the member types, and says which. Members that map to
/// the same C# type are collapsed before the union is formed, so the type arguments are distinct.
/// </summary>
/// <remarks>Immutable value type. Create one with the constructor that takes the member type.</remarks>
public readonly struct Union<T1, T2, T3, T4, T5> : IEquatable<Union<T1, T2, T3, T4, T5>>, IUnionValue
{
    private readonly object? _value;
    private readonly int _index;

    /// <summary>Creates a union holding a <typeparamref name="T1"/>.</summary>
    public Union(T1 value)
    {
        _index = 1;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T2"/>.</summary>
    public Union(T2 value)
    {
        _index = 2;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T3"/>.</summary>
    public Union(T3 value)
    {
        _index = 3;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T4"/>.</summary>
    public Union(T4 value)
    {
        _index = 4;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T5"/>.</summary>
    public Union(T5 value)
    {
        _index = 5;
        _value = value;
    }

    /// <summary>Converts a <typeparamref name="T1"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5>(T1 value) => new(value);

    /// <summary>Converts a <typeparamref name="T2"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5>(T2 value) => new(value);

    /// <summary>Converts a <typeparamref name="T3"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5>(T3 value) => new(value);

    /// <summary>Converts a <typeparamref name="T4"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5>(T4 value) => new(value);

    /// <summary>Converts a <typeparamref name="T5"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5>(T5 value) => new(value);

    /// <summary>The one-based position of the member type that holds the value, or 0 for a default union.</summary>
    public int Index => _index;

    /// <summary>The held value as an object (null for a nullable member that holds null, and for a default union).</summary>
    public object? Value => _value;

    /// <summary>True when the union holds a <typeparamref name="T1"/>.</summary>
    public bool Is1 => _index == 1;

    /// <summary>Returns the held <typeparamref name="T1"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T1 As1() => _index == 1 ? (T1)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 1.");

    /// <summary>True when the union holds a <typeparamref name="T2"/>.</summary>
    public bool Is2 => _index == 2;

    /// <summary>Returns the held <typeparamref name="T2"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T2 As2() => _index == 2 ? (T2)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 2.");

    /// <summary>True when the union holds a <typeparamref name="T3"/>.</summary>
    public bool Is3 => _index == 3;

    /// <summary>Returns the held <typeparamref name="T3"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T3 As3() => _index == 3 ? (T3)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 3.");

    /// <summary>True when the union holds a <typeparamref name="T4"/>.</summary>
    public bool Is4 => _index == 4;

    /// <summary>Returns the held <typeparamref name="T4"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T4 As4() => _index == 4 ? (T4)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 4.");

    /// <summary>True when the union holds a <typeparamref name="T5"/>.</summary>
    public bool Is5 => _index == 5;

    /// <summary>Returns the held <typeparamref name="T5"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T5 As5() => _index == 5 ? (T5)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 5.");

    /// <inheritdoc />
    object? IUnionValue.FromScript(IUnionConverter converter, object? raw)
    {
        if (converter.TryConvert<T1>(raw, out T1 v1))
        {
            return new Union<T1, T2, T3, T4, T5>(v1);
        }

        if (converter.TryConvert<T2>(raw, out T2 v2))
        {
            return new Union<T1, T2, T3, T4, T5>(v2);
        }

        if (converter.TryConvert<T3>(raw, out T3 v3))
        {
            return new Union<T1, T2, T3, T4, T5>(v3);
        }

        if (converter.TryConvert<T4>(raw, out T4 v4))
        {
            return new Union<T1, T2, T3, T4, T5>(v4);
        }

        if (converter.TryConvert<T5>(raw, out T5 v5))
        {
            return new Union<T1, T2, T3, T4, T5>(v5);
        }

        return null;
    }

    /// <inheritdoc />
    public bool Equals(Union<T1, T2, T3, T4, T5> other) => _index == other._index && Equals(_value, other._value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Union<T1, T2, T3, T4, T5> u && Equals(u);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_index, _value);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator ==(Union<T1, T2, T3, T4, T5> left, Union<T1, T2, T3, T4, T5> right) => left.Equals(right);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator !=(Union<T1, T2, T3, T4, T5> left, Union<T1, T2, T3, T4, T5> right) => !left.Equals(right);
}

/// <summary>
/// A Web IDL union of 6 types (Web IDL "union types"): holds exactly one value, of one of the member types, and says which. Members that map to
/// the same C# type are collapsed before the union is formed, so the type arguments are distinct.
/// </summary>
/// <remarks>Immutable value type. Create one with the constructor that takes the member type.</remarks>
public readonly struct Union<T1, T2, T3, T4, T5, T6> : IEquatable<Union<T1, T2, T3, T4, T5, T6>>, IUnionValue
{
    private readonly object? _value;
    private readonly int _index;

    /// <summary>Creates a union holding a <typeparamref name="T1"/>.</summary>
    public Union(T1 value)
    {
        _index = 1;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T2"/>.</summary>
    public Union(T2 value)
    {
        _index = 2;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T3"/>.</summary>
    public Union(T3 value)
    {
        _index = 3;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T4"/>.</summary>
    public Union(T4 value)
    {
        _index = 4;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T5"/>.</summary>
    public Union(T5 value)
    {
        _index = 5;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T6"/>.</summary>
    public Union(T6 value)
    {
        _index = 6;
        _value = value;
    }

    /// <summary>Converts a <typeparamref name="T1"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6>(T1 value) => new(value);

    /// <summary>Converts a <typeparamref name="T2"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6>(T2 value) => new(value);

    /// <summary>Converts a <typeparamref name="T3"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6>(T3 value) => new(value);

    /// <summary>Converts a <typeparamref name="T4"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6>(T4 value) => new(value);

    /// <summary>Converts a <typeparamref name="T5"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6>(T5 value) => new(value);

    /// <summary>Converts a <typeparamref name="T6"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6>(T6 value) => new(value);

    /// <summary>The one-based position of the member type that holds the value, or 0 for a default union.</summary>
    public int Index => _index;

    /// <summary>The held value as an object (null for a nullable member that holds null, and for a default union).</summary>
    public object? Value => _value;

    /// <summary>True when the union holds a <typeparamref name="T1"/>.</summary>
    public bool Is1 => _index == 1;

    /// <summary>Returns the held <typeparamref name="T1"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T1 As1() => _index == 1 ? (T1)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 1.");

    /// <summary>True when the union holds a <typeparamref name="T2"/>.</summary>
    public bool Is2 => _index == 2;

    /// <summary>Returns the held <typeparamref name="T2"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T2 As2() => _index == 2 ? (T2)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 2.");

    /// <summary>True when the union holds a <typeparamref name="T3"/>.</summary>
    public bool Is3 => _index == 3;

    /// <summary>Returns the held <typeparamref name="T3"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T3 As3() => _index == 3 ? (T3)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 3.");

    /// <summary>True when the union holds a <typeparamref name="T4"/>.</summary>
    public bool Is4 => _index == 4;

    /// <summary>Returns the held <typeparamref name="T4"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T4 As4() => _index == 4 ? (T4)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 4.");

    /// <summary>True when the union holds a <typeparamref name="T5"/>.</summary>
    public bool Is5 => _index == 5;

    /// <summary>Returns the held <typeparamref name="T5"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T5 As5() => _index == 5 ? (T5)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 5.");

    /// <summary>True when the union holds a <typeparamref name="T6"/>.</summary>
    public bool Is6 => _index == 6;

    /// <summary>Returns the held <typeparamref name="T6"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T6 As6() => _index == 6 ? (T6)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 6.");

    /// <inheritdoc />
    object? IUnionValue.FromScript(IUnionConverter converter, object? raw)
    {
        if (converter.TryConvert<T1>(raw, out T1 v1))
        {
            return new Union<T1, T2, T3, T4, T5, T6>(v1);
        }

        if (converter.TryConvert<T2>(raw, out T2 v2))
        {
            return new Union<T1, T2, T3, T4, T5, T6>(v2);
        }

        if (converter.TryConvert<T3>(raw, out T3 v3))
        {
            return new Union<T1, T2, T3, T4, T5, T6>(v3);
        }

        if (converter.TryConvert<T4>(raw, out T4 v4))
        {
            return new Union<T1, T2, T3, T4, T5, T6>(v4);
        }

        if (converter.TryConvert<T5>(raw, out T5 v5))
        {
            return new Union<T1, T2, T3, T4, T5, T6>(v5);
        }

        if (converter.TryConvert<T6>(raw, out T6 v6))
        {
            return new Union<T1, T2, T3, T4, T5, T6>(v6);
        }

        return null;
    }

    /// <inheritdoc />
    public bool Equals(Union<T1, T2, T3, T4, T5, T6> other) => _index == other._index && Equals(_value, other._value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Union<T1, T2, T3, T4, T5, T6> u && Equals(u);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_index, _value);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator ==(Union<T1, T2, T3, T4, T5, T6> left, Union<T1, T2, T3, T4, T5, T6> right) => left.Equals(right);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator !=(Union<T1, T2, T3, T4, T5, T6> left, Union<T1, T2, T3, T4, T5, T6> right) => !left.Equals(right);
}

/// <summary>
/// A Web IDL union of 7 types (Web IDL "union types"): holds exactly one value, of one of the member types, and says which. Members that map to
/// the same C# type are collapsed before the union is formed, so the type arguments are distinct.
/// </summary>
/// <remarks>Immutable value type. Create one with the constructor that takes the member type.</remarks>
public readonly struct Union<T1, T2, T3, T4, T5, T6, T7> : IEquatable<Union<T1, T2, T3, T4, T5, T6, T7>>, IUnionValue
{
    private readonly object? _value;
    private readonly int _index;

    /// <summary>Creates a union holding a <typeparamref name="T1"/>.</summary>
    public Union(T1 value)
    {
        _index = 1;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T2"/>.</summary>
    public Union(T2 value)
    {
        _index = 2;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T3"/>.</summary>
    public Union(T3 value)
    {
        _index = 3;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T4"/>.</summary>
    public Union(T4 value)
    {
        _index = 4;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T5"/>.</summary>
    public Union(T5 value)
    {
        _index = 5;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T6"/>.</summary>
    public Union(T6 value)
    {
        _index = 6;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T7"/>.</summary>
    public Union(T7 value)
    {
        _index = 7;
        _value = value;
    }

    /// <summary>Converts a <typeparamref name="T1"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7>(T1 value) => new(value);

    /// <summary>Converts a <typeparamref name="T2"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7>(T2 value) => new(value);

    /// <summary>Converts a <typeparamref name="T3"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7>(T3 value) => new(value);

    /// <summary>Converts a <typeparamref name="T4"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7>(T4 value) => new(value);

    /// <summary>Converts a <typeparamref name="T5"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7>(T5 value) => new(value);

    /// <summary>Converts a <typeparamref name="T6"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7>(T6 value) => new(value);

    /// <summary>Converts a <typeparamref name="T7"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7>(T7 value) => new(value);

    /// <summary>The one-based position of the member type that holds the value, or 0 for a default union.</summary>
    public int Index => _index;

    /// <summary>The held value as an object (null for a nullable member that holds null, and for a default union).</summary>
    public object? Value => _value;

    /// <summary>True when the union holds a <typeparamref name="T1"/>.</summary>
    public bool Is1 => _index == 1;

    /// <summary>Returns the held <typeparamref name="T1"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T1 As1() => _index == 1 ? (T1)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 1.");

    /// <summary>True when the union holds a <typeparamref name="T2"/>.</summary>
    public bool Is2 => _index == 2;

    /// <summary>Returns the held <typeparamref name="T2"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T2 As2() => _index == 2 ? (T2)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 2.");

    /// <summary>True when the union holds a <typeparamref name="T3"/>.</summary>
    public bool Is3 => _index == 3;

    /// <summary>Returns the held <typeparamref name="T3"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T3 As3() => _index == 3 ? (T3)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 3.");

    /// <summary>True when the union holds a <typeparamref name="T4"/>.</summary>
    public bool Is4 => _index == 4;

    /// <summary>Returns the held <typeparamref name="T4"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T4 As4() => _index == 4 ? (T4)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 4.");

    /// <summary>True when the union holds a <typeparamref name="T5"/>.</summary>
    public bool Is5 => _index == 5;

    /// <summary>Returns the held <typeparamref name="T5"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T5 As5() => _index == 5 ? (T5)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 5.");

    /// <summary>True when the union holds a <typeparamref name="T6"/>.</summary>
    public bool Is6 => _index == 6;

    /// <summary>Returns the held <typeparamref name="T6"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T6 As6() => _index == 6 ? (T6)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 6.");

    /// <summary>True when the union holds a <typeparamref name="T7"/>.</summary>
    public bool Is7 => _index == 7;

    /// <summary>Returns the held <typeparamref name="T7"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T7 As7() => _index == 7 ? (T7)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 7.");

    /// <inheritdoc />
    object? IUnionValue.FromScript(IUnionConverter converter, object? raw)
    {
        if (converter.TryConvert<T1>(raw, out T1 v1))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7>(v1);
        }

        if (converter.TryConvert<T2>(raw, out T2 v2))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7>(v2);
        }

        if (converter.TryConvert<T3>(raw, out T3 v3))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7>(v3);
        }

        if (converter.TryConvert<T4>(raw, out T4 v4))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7>(v4);
        }

        if (converter.TryConvert<T5>(raw, out T5 v5))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7>(v5);
        }

        if (converter.TryConvert<T6>(raw, out T6 v6))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7>(v6);
        }

        if (converter.TryConvert<T7>(raw, out T7 v7))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7>(v7);
        }

        return null;
    }

    /// <inheritdoc />
    public bool Equals(Union<T1, T2, T3, T4, T5, T6, T7> other) => _index == other._index && Equals(_value, other._value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Union<T1, T2, T3, T4, T5, T6, T7> u && Equals(u);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_index, _value);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator ==(Union<T1, T2, T3, T4, T5, T6, T7> left, Union<T1, T2, T3, T4, T5, T6, T7> right) => left.Equals(right);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator !=(Union<T1, T2, T3, T4, T5, T6, T7> left, Union<T1, T2, T3, T4, T5, T6, T7> right) => !left.Equals(right);
}

/// <summary>
/// A Web IDL union of 8 types (Web IDL "union types"): holds exactly one value, of one of the member types, and says which. Members that map to
/// the same C# type are collapsed before the union is formed, so the type arguments are distinct.
/// </summary>
/// <remarks>Immutable value type. Create one with the constructor that takes the member type.</remarks>
public readonly struct Union<T1, T2, T3, T4, T5, T6, T7, T8> : IEquatable<Union<T1, T2, T3, T4, T5, T6, T7, T8>>, IUnionValue
{
    private readonly object? _value;
    private readonly int _index;

    /// <summary>Creates a union holding a <typeparamref name="T1"/>.</summary>
    public Union(T1 value)
    {
        _index = 1;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T2"/>.</summary>
    public Union(T2 value)
    {
        _index = 2;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T3"/>.</summary>
    public Union(T3 value)
    {
        _index = 3;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T4"/>.</summary>
    public Union(T4 value)
    {
        _index = 4;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T5"/>.</summary>
    public Union(T5 value)
    {
        _index = 5;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T6"/>.</summary>
    public Union(T6 value)
    {
        _index = 6;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T7"/>.</summary>
    public Union(T7 value)
    {
        _index = 7;
        _value = value;
    }

    /// <summary>Creates a union holding a <typeparamref name="T8"/>.</summary>
    public Union(T8 value)
    {
        _index = 8;
        _value = value;
    }

    /// <summary>Converts a <typeparamref name="T1"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7, T8>(T1 value) => new(value);

    /// <summary>Converts a <typeparamref name="T2"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7, T8>(T2 value) => new(value);

    /// <summary>Converts a <typeparamref name="T3"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7, T8>(T3 value) => new(value);

    /// <summary>Converts a <typeparamref name="T4"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7, T8>(T4 value) => new(value);

    /// <summary>Converts a <typeparamref name="T5"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7, T8>(T5 value) => new(value);

    /// <summary>Converts a <typeparamref name="T6"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7, T8>(T6 value) => new(value);

    /// <summary>Converts a <typeparamref name="T7"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7, T8>(T7 value) => new(value);

    /// <summary>Converts a <typeparamref name="T8"/> into the union, so a member value can be passed where the union is expected.</summary>
    public static implicit operator Union<T1, T2, T3, T4, T5, T6, T7, T8>(T8 value) => new(value);

    /// <summary>The one-based position of the member type that holds the value, or 0 for a default union.</summary>
    public int Index => _index;

    /// <summary>The held value as an object (null for a nullable member that holds null, and for a default union).</summary>
    public object? Value => _value;

    /// <summary>True when the union holds a <typeparamref name="T1"/>.</summary>
    public bool Is1 => _index == 1;

    /// <summary>Returns the held <typeparamref name="T1"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T1 As1() => _index == 1 ? (T1)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 1.");

    /// <summary>True when the union holds a <typeparamref name="T2"/>.</summary>
    public bool Is2 => _index == 2;

    /// <summary>Returns the held <typeparamref name="T2"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T2 As2() => _index == 2 ? (T2)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 2.");

    /// <summary>True when the union holds a <typeparamref name="T3"/>.</summary>
    public bool Is3 => _index == 3;

    /// <summary>Returns the held <typeparamref name="T3"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T3 As3() => _index == 3 ? (T3)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 3.");

    /// <summary>True when the union holds a <typeparamref name="T4"/>.</summary>
    public bool Is4 => _index == 4;

    /// <summary>Returns the held <typeparamref name="T4"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T4 As4() => _index == 4 ? (T4)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 4.");

    /// <summary>True when the union holds a <typeparamref name="T5"/>.</summary>
    public bool Is5 => _index == 5;

    /// <summary>Returns the held <typeparamref name="T5"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T5 As5() => _index == 5 ? (T5)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 5.");

    /// <summary>True when the union holds a <typeparamref name="T6"/>.</summary>
    public bool Is6 => _index == 6;

    /// <summary>Returns the held <typeparamref name="T6"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T6 As6() => _index == 6 ? (T6)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 6.");

    /// <summary>True when the union holds a <typeparamref name="T7"/>.</summary>
    public bool Is7 => _index == 7;

    /// <summary>Returns the held <typeparamref name="T7"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T7 As7() => _index == 7 ? (T7)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 7.");

    /// <summary>True when the union holds a <typeparamref name="T8"/>.</summary>
    public bool Is8 => _index == 8;

    /// <summary>Returns the held <typeparamref name="T8"/>.</summary>
    /// <exception cref="InvalidOperationException">The union holds a different member type.</exception>
    public T8 As8() => _index == 8 ? (T8)_value! : throw new InvalidOperationException("The union holds member " + _index + ", not 8.");

    /// <inheritdoc />
    object? IUnionValue.FromScript(IUnionConverter converter, object? raw)
    {
        if (converter.TryConvert<T1>(raw, out T1 v1))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7, T8>(v1);
        }

        if (converter.TryConvert<T2>(raw, out T2 v2))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7, T8>(v2);
        }

        if (converter.TryConvert<T3>(raw, out T3 v3))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7, T8>(v3);
        }

        if (converter.TryConvert<T4>(raw, out T4 v4))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7, T8>(v4);
        }

        if (converter.TryConvert<T5>(raw, out T5 v5))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7, T8>(v5);
        }

        if (converter.TryConvert<T6>(raw, out T6 v6))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7, T8>(v6);
        }

        if (converter.TryConvert<T7>(raw, out T7 v7))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7, T8>(v7);
        }

        if (converter.TryConvert<T8>(raw, out T8 v8))
        {
            return new Union<T1, T2, T3, T4, T5, T6, T7, T8>(v8);
        }

        return null;
    }

    /// <inheritdoc />
    public bool Equals(Union<T1, T2, T3, T4, T5, T6, T7, T8> other) => _index == other._index && Equals(_value, other._value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Union<T1, T2, T3, T4, T5, T6, T7, T8> u && Equals(u);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_index, _value);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator ==(Union<T1, T2, T3, T4, T5, T6, T7, T8> left, Union<T1, T2, T3, T4, T5, T6, T7, T8> right) => left.Equals(right);

    /// <summary>Compares two unions by member position and value.</summary>
    public static bool operator !=(Union<T1, T2, T3, T4, T5, T6, T7, T8> left, Union<T1, T2, T3, T4, T5, T6, T7, T8> right) => !left.Equals(right);
}
