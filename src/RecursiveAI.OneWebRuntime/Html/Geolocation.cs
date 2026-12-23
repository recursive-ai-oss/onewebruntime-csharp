using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Html;

public partial class Navigator
{
    /// <summary><c>geolocation</c> (Geolocation §4), answered from <see cref="WebHost.Geolocation"/>.</summary>
    public virtual partial Geolocation Geolocation => Context.Geolocation ??= new Geolocation(Context);
}

/// <summary>Geolocation §6. The position is the host's, known at once, so no request times out.</summary>
public partial class Geolocation
{
    private readonly ScriptingContext? _context;
    private readonly Dictionary<int, (PositionCallback Success, PositionErrorCallback? Error)> _watches = [];
    private int _lastWatch;

    internal Geolocation(ScriptingContext context)
        : this() => _context = context;

    private ScriptingContext Context => _context ?? throw new InvalidOperationException("This Geolocation has no document.");

    /// <summary>Implements <c>getCurrentPosition</c>.</summary>
    public virtual partial void GetCurrentPosition(PositionCallback successCallback, PositionErrorCallback? errorCallback, PositionOptions? options)
    {
        ArgumentNullException.ThrowIfNull(successCallback);
        _ = ReportAsync(successCallback, errorCallback, null);
    }

    /// <summary>Implements <c>watchPosition</c>.</summary>
    public virtual partial int WatchPosition(PositionCallback successCallback, PositionErrorCallback? errorCallback, PositionOptions? options)
    {
        ArgumentNullException.ThrowIfNull(successCallback);
        if (_watches.Count == 0 && Context.Dom is not { IsReleased: true })
        {
            Context.Host.Geolocation.Changed += OnChanged;
        }

        int id = ++_lastWatch;
        _watches[id] = (successCallback, errorCallback);
        _ = ReportAsync(successCallback, errorCallback, id);
        return id;
    }

    /// <summary>Implements <c>clearWatch</c>.</summary>
    public virtual partial void ClearWatch(int watchId)
    {
        if (_watches.Remove(watchId) && _watches.Count == 0)
        {
            Context.Host.Geolocation.Changed -= OnChanged;
        }
    }

    // The document is going: the source outlives it.
    internal void Release()
    {
        _watches.Clear();
        Context.Host.Geolocation.Changed -= OnChanged;
    }

    private void OnChanged()
    {
        foreach ((int id, (PositionCallback success, PositionErrorCallback? error)) in _watches)
        {
            _ = ReportAsync(success, error, id);
        }
    }

    private async Task ReportAsync(PositionCallback success, PositionErrorCallback? error, int? watch)
    {
        ScriptingContext context = Context;
        string origin = context.OriginString;
        bool secure = Uri.TryCreate(origin, UriKind.Absolute, out Uri? url) && Fetch.Referrers.IsTrustworthy(url);
        PermissionState state = PermissionState.Denied;
        if (secure)
        {
            IPermissionPrompt prompt = context.Host.Permissions;
            state = await prompt.QueryAsync("geolocation", origin, CancellationToken.None).ConfigureAwait(true);
            if (state == PermissionState.Prompt)
            {
                state = await prompt.RequestAsync("geolocation", origin, CancellationToken.None).ConfigureAwait(true);
            }
        }

        context.Loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            if (watch is { } id && !_watches.ContainsKey(id))
            {
                return;
            }

            if (state != PermissionState.Granted)
            {
                error?.Invoke(new GeolocationPositionError(GeolocationPositionError.PermissionDenied, secure ? "User denied Geolocation" : "Only secure origins are allowed."));
            }
            else if (context.Host.Geolocation.Position is not { } position)
            {
                error?.Invoke(new GeolocationPositionError(GeolocationPositionError.PositionUnavailable, "Position unavailable"));
            }
            else
            {
                success(new GeolocationPosition(new GeolocationCoordinates(position), (ulong)context.Host.Clock.UtcNow.ToUnixTimeMilliseconds()));
            }
        });
    }
}

public partial class GeolocationPosition
{
    private readonly GeolocationCoordinates _coords = null!;
    private readonly ulong _timestamp;

    internal GeolocationPosition(GeolocationCoordinates coords, ulong timestamp)
        : this()
    {
        _coords = coords;
        _timestamp = timestamp;
    }

    /// <summary>Implements <c>coords</c>.</summary>
    public virtual partial GeolocationCoordinates Coords => _coords;

    /// <summary>Implements <c>timestamp</c>.</summary>
    public virtual partial ulong Timestamp => _timestamp;

    /// <summary>Implements <c>toJSON</c>.</summary>
    public virtual partial object ToJSON() => new Dictionary<string, object> { ["coords"] = _coords.ToJSON(), ["timestamp"] = _timestamp };
}

public partial class GeolocationCoordinates
{
    private readonly GeolocationReading _reading = null!;

    internal GeolocationCoordinates(GeolocationReading reading)
        : this() => _reading = reading;

    /// <summary>Implements <c>accuracy</c>.</summary>
    public virtual partial double Accuracy => _reading.Accuracy;

    /// <summary>Implements <c>latitude</c>.</summary>
    public virtual partial double Latitude => _reading.Latitude;

    /// <summary>Implements <c>longitude</c>.</summary>
    public virtual partial double Longitude => _reading.Longitude;

    /// <summary>Implements <c>altitude</c>.</summary>
    public virtual partial double? Altitude => _reading.Altitude;

    /// <summary>Implements <c>altitudeAccuracy</c>.</summary>
    public virtual partial double? AltitudeAccuracy => _reading.AltitudeAccuracy;

    /// <summary>Implements <c>heading</c>.</summary>
    public virtual partial double? Heading => _reading.Heading;

    /// <summary>Implements <c>speed</c>.</summary>
    public virtual partial double? Speed => _reading.Speed;

    /// <summary>Implements <c>toJSON</c>.</summary>
    public virtual partial object ToJSON() => new Dictionary<string, object?>
    {
        ["accuracy"] = Accuracy,
        ["latitude"] = Latitude,
        ["longitude"] = Longitude,
        ["altitude"] = Altitude,
        ["altitudeAccuracy"] = AltitudeAccuracy,
        ["heading"] = Heading,
        ["speed"] = Speed,
    };
}

public partial class GeolocationPositionError
{
    private readonly ushort _code;
    private readonly string _message = string.Empty;

    internal GeolocationPositionError(ushort code, string message)
        : this()
    {
        _code = code;
        _message = message;
    }

    /// <summary>Implements <c>code</c>.</summary>
    public virtual partial ushort Code => _code;

    /// <summary>Implements <c>message</c>.</summary>
    public virtual partial string Message => _message;
}
