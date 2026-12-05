using System;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Implements <c>ValidityState</c> (HTML 4.10.20.2) for the elements whose flags the mutable layer stores: form-associated custom elements.</summary>
public partial class ValidityState
{
    private readonly Func<ValidationProblems> _flags = static () => ValidationProblems.None;

    internal ValidityState(Func<ValidationProblems> flags)
        : this()
    {
        _flags = flags;
    }

    private bool Has(ValidationProblems flag) => (_flags() & flag) != 0;

    /// <summary>Implements <c>valueMissing</c>.</summary>
    public virtual partial bool ValueMissing => Has(ValidationProblems.ValueMissing);

    /// <summary>Implements <c>typeMismatch</c>.</summary>
    public virtual partial bool TypeMismatch => Has(ValidationProblems.TypeMismatch);

    /// <summary>Implements <c>patternMismatch</c>.</summary>
    public virtual partial bool PatternMismatch => Has(ValidationProblems.PatternMismatch);

    /// <summary>Implements <c>tooLong</c>.</summary>
    public virtual partial bool TooLong => Has(ValidationProblems.TooLong);

    /// <summary>Implements <c>tooShort</c>.</summary>
    public virtual partial bool TooShort => Has(ValidationProblems.TooShort);

    /// <summary>Implements <c>rangeUnderflow</c>.</summary>
    public virtual partial bool RangeUnderflow => Has(ValidationProblems.RangeUnderflow);

    /// <summary>Implements <c>rangeOverflow</c>.</summary>
    public virtual partial bool RangeOverflow => Has(ValidationProblems.RangeOverflow);

    /// <summary>Implements <c>stepMismatch</c>.</summary>
    public virtual partial bool StepMismatch => Has(ValidationProblems.StepMismatch);

    /// <summary>Implements <c>badInput</c>.</summary>
    public virtual partial bool BadInput => Has(ValidationProblems.BadInput);

    /// <summary>Implements <c>customError</c>.</summary>
    public virtual partial bool CustomError => Has(ValidationProblems.CustomError);

    /// <summary>Implements <c>valid</c>: no flag is set.</summary>
    public virtual partial bool Valid => _flags() == ValidationProblems.None;
}
