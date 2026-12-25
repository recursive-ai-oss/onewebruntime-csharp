namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>What <c>navigator.connection</c> reports (Network Information API). Nothing here is read from the machine.</summary>
public sealed record NetworkConditions
{
    /// <summary><c>effectiveType</c>: <c>slow-2g</c>, <c>2g</c>, <c>3g</c> or <c>4g</c>. Default <c>4g</c>; any other text reports <c>4g</c>.</summary>
    public string EffectiveType { get; init; } = "4g";

    /// <summary><c>downlink</c> in megabits per second. Default 10.</summary>
    public double Downlink { get; init; } = 10;

    /// <summary><c>rtt</c>, the round-trip time in milliseconds. Default 50.</summary>
    public int RoundTripTime { get; init; } = 50;

    /// <summary><c>saveData</c>: whether the user asked for less data to be used. Default false.</summary>
    public bool SaveData { get; init; }
}

/// <summary>
/// What <c>navigator.getBattery()</c> reports (Battery Status API). The defaults are what the specification gives a device that cannot
/// tell, or has no battery: charging and full.
/// </summary>
public sealed record BatteryState
{
    /// <summary><c>charging</c>. Default true.</summary>
    public bool Charging { get; init; } = true;

    /// <summary><c>chargingTime</c>, the seconds until full. Default 0.</summary>
    public double ChargingTime { get; init; }

    /// <summary><c>dischargingTime</c>, the seconds until empty. Default positive infinity.</summary>
    public double DischargingTime { get; init; } = double.PositiveInfinity;

    /// <summary><c>level</c> from 0 to 1. Default 1.</summary>
    public double Level { get; init; } = 1;
}
