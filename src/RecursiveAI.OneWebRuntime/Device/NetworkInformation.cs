using System;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Device
{
    /// <summary><c>NetworkInformation</c> (Network Information API), answered from <see cref="NavigatorInfo.Connection"/>.</summary>
    public partial class NetworkInformation
    {
        private readonly ScriptingContext? _context;
        private NetworkConditions _told = new();

        internal NetworkInformation(ScriptingContext context)
            : this()
        {
            _context = context;
            _told = Conditions;
        }

        private NetworkConditions Conditions => _context?.Host.Navigator.Connection ?? _told;

        /// <summary><c>type</c>: <c>unknown</c>; the kind of network is not told to pages.</summary>
        public virtual partial ConnectionType Type => ConnectionType.Unknown;

        /// <summary><c>downlinkMax</c>: infinity, as for a network of unknown type.</summary>
        public virtual partial double DownlinkMax => double.PositiveInfinity;

        /// <summary><c>effectiveType</c>.</summary>
        public virtual partial EffectiveConnectionType EffectiveType => Conditions.EffectiveType switch
        {
            "slow-2g" => EffectiveConnectionType.Slow2g,
            "2g" => EffectiveConnectionType._2g,
            "3g" => EffectiveConnectionType._3g,
            _ => EffectiveConnectionType._4g,
        };

        /// <summary><c>downlink</c>.</summary>
        public virtual partial double Downlink => Conditions.Downlink;

        /// <summary><c>rtt</c>.</summary>
        public virtual partial ulong Rtt => (ulong)Math.Max(0, Conditions.RoundTripTime);

        /// <summary><c>saveData</c> (Save Data API).</summary>
        public virtual partial bool SaveData => Conditions.SaveData;

        internal void HostSettingsChanged()
        {
            if (_context is { } context && _told != Conditions)
            {
                _told = Conditions;
                context.Loop.QueueTask(TaskSource.DomManipulation, () => this.DispatchEventReportingErrors(new Dom.Event("change"), context.Loop));
            }
        }
    }

    /// <summary><c>BatteryManager</c> (Battery Status API), answered from <see cref="NavigatorInfo.Battery"/>.</summary>
    public partial class BatteryManager
    {
        private readonly ScriptingContext? _context;
        private BatteryState _told = new();

        internal BatteryManager(ScriptingContext context)
            : this()
        {
            _context = context;
            _told = State;
        }

        private BatteryState State => _context?.Host.Navigator.Battery ?? _told;

        /// <summary><c>charging</c>.</summary>
        public virtual partial bool Charging => State.Charging;

        /// <summary><c>chargingTime</c> in seconds.</summary>
        public virtual partial double ChargingTime => State.ChargingTime;

        /// <summary><c>dischargingTime</c> in seconds.</summary>
        public virtual partial double DischargingTime => State.DischargingTime;

        /// <summary><c>level</c>.</summary>
        public virtual partial double Level => State.Level;

        internal void HostSettingsChanged()
        {
            BatteryState before = _told, now = State;
            _told = now;
            Tell(before.Charging != now.Charging, "chargingchange");
            Tell(before.ChargingTime != now.ChargingTime, "chargingtimechange");
            Tell(before.DischargingTime != now.DischargingTime, "dischargingtimechange");
            Tell(before.Level != now.Level, "levelchange");
        }

        private void Tell(bool changed, string type)
        {
            if (changed && _context is { } context)
            {
                context.Loop.QueueTask(TaskSource.DomManipulation, () => this.DispatchEventReportingErrors(new Dom.Event(type), context.Loop));
            }
        }
    }
}

namespace RecursiveAI.OneWebRuntime.Hosting
{
    public partial class ScriptingContext
    {
        internal Device.NetworkInformation? NetworkInformation { get; set; }

        internal Device.BatteryManager? BatteryManager { get; set; }

        // Device Memory: the value is rounded down to a power of two and kept within 0.25 and 8 GB.
        internal double ReportedDeviceMemory
        {
            get
            {
                double memory = Host.Navigator.DeviceMemory;
                return memory >= 8 ? 8 : memory >= 4 ? 4 : memory >= 2 ? 2 : memory >= 1 ? 1 : memory >= 0.5 ? 0.5 : 0.25;
            }
        }
    }
}
