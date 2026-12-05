using System;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The <c>object</c> element (HTML §4.8.8): a listed form-associated element that is barred from constraint validation.
/// Nested browsing contexts and plugins belong to navigation, so the content document and window are always null.
/// </summary>
public partial class HTMLObjectElement
{
    private string _customValidity = string.Empty;

    /// <summary>Implements <c>form</c>.</summary>
    public virtual partial HTMLFormElement? Form => Forms.FormOwner(this);

    /// <summary>Implements <c>contentDocument</c>: null, the element has no nested browsing context.</summary>
    public virtual partial Document? ContentDocument => null;

    /// <summary>Implements <c>contentWindow</c>: null, the element has no nested browsing context.</summary>
    public virtual partial Window? ContentWindow => null;

    /// <summary>Implements <c>getSVGDocument()</c>: null, as <see cref="ContentDocument"/>.</summary>
    public virtual partial Document? GetSVGDocument() => null;

    /// <summary>Implements <c>willValidate</c>: false, an <c>object</c> is always barred from constraint validation.</summary>
    public virtual partial bool WillValidate => Validation.WillValidate(this);

    /// <summary>Implements <c>validity</c>.</summary>
    public virtual partial ValidityState Validity => Validation.StateOf(this);

    /// <summary>Implements <c>validationMessage</c>: empty, the element is barred.</summary>
    public virtual partial string ValidationMessage => Validation.Message(this);

    /// <summary>Implements <c>checkValidity()</c>: true.</summary>
    public virtual partial bool CheckValidity() => Validation.Check(this);

    /// <summary>Implements <c>reportValidity()</c>: true.</summary>
    public virtual partial bool ReportValidity() => Validation.Report(this);

    /// <summary>Implements <c>setCustomValidity(error)</c>.</summary>
    public virtual partial void SetCustomValidity(string error)
    {
        ArgumentNullException.ThrowIfNull(error);
        _customValidity = error;
    }

    internal override string CustomValidityMessage => _customValidity;
}
