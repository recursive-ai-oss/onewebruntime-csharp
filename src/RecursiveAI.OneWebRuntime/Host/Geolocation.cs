using System;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>A position as the host knows it.</summary>
/// <param name="Latitude">Degrees.</param>
/// <param name="Longitude">Degrees.</param>
/// <param name="Accuracy">Metres.</param>
public sealed record GeolocationReading(double Latitude, double Longitude, double Accuracy)
{
    /// <summary>Metres above the ellipsoid.</summary>
    public double? Altitude { get; init; }

    /// <summary>Metres.</summary>
    public double? AltitudeAccuracy { get; init; }

    /// <summary>Degrees clockwise from true north.</summary>
    public double? Heading { get; init; }

    /// <summary>Metres per second.</summary>
    public double? Speed { get; init; }
}

/// <summary>
/// Where <c>navigator.geolocation</c> gets its answers. Whether a page may have them is <see cref="WebHost.Permissions"/>' to say
/// (<c>geolocation</c>). Change it on the page's thread.
/// </summary>
public sealed class GeolocationSource
{
    private GeolocationReading? _position;

    /// <summary>The position; null when it is unavailable, which pages are told as an error.</summary>
    public GeolocationReading? Position
    {
        get => _position;
        set
        {
            if (_position != value)
            {
                _position = value;
                Refresh();
            }
        }
    }

    /// <summary>Raised when the watching pages should be answered again.</summary>
    public event Action? Changed;

    /// <summary>Answers the watching pages again, as after a permission changed.</summary>
    public void Refresh() => Changed?.Invoke();
}
