using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The constraint validation API (HTML §4.10.20) that every validatable control shares.</summary>
internal static class Validation
{
    /// <summary>Whether the control is a candidate for constraint validation (not barred): <c>willValidate</c>.</summary>
    public static bool WillValidate(HTMLElement e) => !e.IsBarredFromValidation;

    /// <summary>The control's <c>ValidityState</c>, a live view over its current problems.</summary>
    public static ValidityState StateOf(HTMLElement e) => new(() => e.IsBarredFromValidation ? ValidationProblems.None : e.ValidationProblemFlags());

    /// <summary>The <c>validationMessage</c>: empty unless the control is a candidate with a problem; the custom message wins over the built-in one.</summary>
    public static string Message(HTMLElement e)
    {
        if (e.IsBarredFromValidation)
        {
            return string.Empty;
        }
        var flags = e.ValidationProblemFlags();
        if (flags == ValidationProblems.None)
        {
            return string.Empty;
        }
        if (e.FaceInternals is { } face)
        {
            // setValidity's message is the validation message whatever flag carried it.
            return face.ValidationMessage;
        }
        if ((flags & ValidationProblems.CustomError) != 0 && e.CustomValidityMessage.Length > 0)
        {
            return e.CustomValidityMessage;
        }
        return (flags & (ValidationProblems.ValueMissing | ValidationProblems.TypeMismatch | ValidationProblems.PatternMismatch | ValidationProblems.TooLong | ValidationProblems.TooShort | ValidationProblems.RangeUnderflow | ValidationProblems.RangeOverflow | ValidationProblems.StepMismatch | ValidationProblems.BadInput)) switch
        {
            var f when (f & ValidationProblems.ValueMissing) != 0 => "Please fill out this field.",
            var f when (f & ValidationProblems.TypeMismatch) != 0 => TypeMismatchMessage(e),
            var f when (f & ValidationProblems.PatternMismatch) != 0 => "Please match the requested format.",
            var f when (f & ValidationProblems.TooLong) != 0 => "Please shorten this text.",
            var f when (f & ValidationProblems.TooShort) != 0 => "Please lengthen this text.",
            var f when (f & ValidationProblems.RangeUnderflow) != 0 => "Value must be greater than or equal to the minimum.",
            var f when (f & ValidationProblems.RangeOverflow) != 0 => "Value must be less than or equal to the maximum.",
            var f when (f & ValidationProblems.StepMismatch) != 0 => "Please enter a valid value.",
            _ => "Please enter a valid value.",
        };
    }

    // The wording is the one pages and their users know from Chrome.
    private static string TypeMismatchMessage(HTMLElement e)
    {
        if (e is not HTMLInputElement input || input.Type is not ("email" or "url"))
        {
            return "Please enter a valid value.";
        }
        if (input.Type == "url")
        {
            return "Please enter a URL.";
        }
        string value = input.Value;
        if (!input.HasAttribute("multiple"))
        {
            return EmailMessage(value);
        }
        foreach (string address in value.Split(','))
        {
            if (address.Length == 0)
            {
                return "Please enter a non-empty email address.";
            }
            if (!IsValidEmail(address))
            {
                return EmailMessage(address);
            }
        }
        return "Please enter an email address.";
    }

    // What is wrong with an address that is not valid, the first of it.
    private static string EmailMessage(string address)
    {
        int at = address.IndexOf('@', StringComparison.Ordinal);
        if (at < 0)
        {
            return "Please include an '@' in the email address. '" + address + "' is missing an '@'.";
        }
        if (at == 0)
        {
            return "Please enter a part followed by '@'. '" + address + "' is incomplete.";
        }
        if (at == address.Length - 1)
        {
            return "Please enter a part following '@'. '" + address + "' is incomplete.";
        }
        string local = address[..at], domain = address[(at + 1)..];
        if (FirstOutside(local, LocalPunctuation) is { } inLocal)
        {
            return "A part followed by '@' should not contain the symbol '" + inLocal + "'.";
        }
        if (FirstOutside(domain, ".-") is { } inDomain)
        {
            return "A part following '@' should not contain the symbol '" + inDomain + "'.";
        }
        if (domain[0] == '.' || domain[^1] == '.' || domain.Contains("..", StringComparison.Ordinal))
        {
            return "'.' is used at a wrong position in '" + domain + "'.";
        }
        return "Please enter an email address.";
    }

    // The first character that is neither an ASCII letter or digit nor one of those allowed, whole if it takes two code units.
    private static string? FirstOutside(string text, string allowed)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiLetterOrDigit(text[i]) && !allowed.Contains(text[i], StringComparison.Ordinal))
            {
                return text.Substring(i, char.IsSurrogatePair(text, i) ? 2 : 1);
            }
        }
        return null;
    }

    private const string LocalPunctuation = ".!#$%&'*+/=?^_`{|}~-";

    /// <summary>
    /// <c>checkValidity()</c> (HTML §4.10.20.3 "statically validate the constraints" for one element): true for a barred or valid control;
    /// otherwise fires a cancelable <c>invalid</c> event and returns false.
    /// </summary>
    public static bool Check(HTMLElement e) => Check(e, out _);

    /// <summary>As <see cref="Check(HTMLElement)"/>, also telling whether the <c>invalid</c> event was canceled.</summary>
    public static bool Check(HTMLElement e, out bool canceled)
    {
        canceled = false;
        if (e.IsBarredFromValidation || e.ValidationProblemFlags() == ValidationProblems.None)
        {
            return true;
        }
        canceled = !Fire.Simple(e, "invalid", bubbles: false, cancelable: true);
        return false;
    }

    /// <summary><c>reportValidity()</c>: as <see cref="Check(HTMLElement)"/>; with no validation UI the only extra step is moving focus to the control when the event was not canceled.</summary>
    public static bool Report(HTMLElement e)
    {
        if (Check(e, out bool canceled))
        {
            return true;
        }
        if (!canceled)
        {
            e.FocusingSteps(preventScroll: false, focusVisible: null, autofocus: false);
        }
        return false;
    }

    /// <summary>Whether <paramref name="value"/> is a valid e-mail address (HTML §4.10.5.1.5).</summary>
    public static bool IsValidEmail(string value)
    {
        int at = value.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at != value.LastIndexOf('@') || at == value.Length - 1)
        {
            return false;
        }
        for (int i = 0; i < at; i++)
        {
            char c = value[i];
            if (!(char.IsAsciiLetterOrDigit(c) || LocalPunctuation.Contains(c, StringComparison.Ordinal)))
            {
                return false;
            }
        }
        foreach (var label in value.Substring(at + 1).Split('.'))
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-')
            {
                return false;
            }
            foreach (char c in label)
            {
                if (!(char.IsAsciiLetterOrDigit(c) || c == '-'))
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>
    /// Whether <paramref name="value"/> matches a <c>pattern</c> attribute (HTML §4.10.5.3.? : the pattern anchored as <c>^(?:pattern)$</c>); an
    /// invalid pattern, or a match that takes too long, counts as matching. Bounded by a match timeout.
    /// </summary>
    public static bool MatchesPattern(string pattern, string value)
    {
        try
        {
            return Regex.IsMatch(value, "^(?:" + pattern + ")$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    /// <summary>The length of a value in UTF-16 code units, as <c>maxlength</c> and <c>minlength</c> count it.</summary>
    public static int Length(string value) => value.Length;
}

public partial class HTMLElement
{
    /// <summary>Whether the element is barred from constraint validation (not a candidate): the default for elements that are not validatable controls.</summary>
    internal virtual bool IsBarredFromValidation => FaceInternals is not { } face || !face.WillValidate;

    /// <summary>The control's current problems, assuming it is a candidate.</summary>
    internal virtual ValidationProblems ValidationProblemFlags() => FaceInternals?.Validity ?? ValidationProblems.None;

    /// <summary>The element's internals when it is a form-associated custom element that attached them; its validity, form value and disabled state come from there (HTML §4.13.7).</summary>
    internal RecursiveAI.OneHtml.Mutation.ElementInternals? FaceInternals { get; set; }

    /// <summary>The message given to <c>setCustomValidity</c>.</summary>
    internal virtual string CustomValidityMessage => string.Empty;

    /// <summary>Whether the element is a form-associated custom element (a defined custom element whose class opted in).</summary>
    internal bool IsFormAssociatedCustomElement => CustomElementsHost is { } h && h.Core.GetDefinition(MNode) is { FormAssociated: true } && h.Core.GetState(MNode) == CustomElementState.Custom;
}
