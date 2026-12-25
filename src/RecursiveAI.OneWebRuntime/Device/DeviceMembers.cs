using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Device;

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class Navigator
    {
        /// <summary><c>navigator.connection</c>.</summary>
        public virtual partial NetworkInformation Connection => Context.NetworkInformation ??= new NetworkInformation(Context);

        /// <summary><c>navigator.deviceMemory</c>: <see cref="Host.NavigatorInfo.DeviceMemory"/>, coarsened.</summary>
        public virtual partial double DeviceMemory => Context.ReportedDeviceMemory;

        /// <summary><c>navigator.doNotTrack</c>: <see cref="Host.NavigatorInfo.DoNotTrack"/>.</summary>
        public virtual partial string? DoNotTrack => Context.Host.Navigator.DoNotTrack;

        /// <summary><c>navigator.getBattery()</c>: the same object every time.</summary>
        public virtual partial Task<BatteryManager> GetBattery() => Task.FromResult(Context.BatteryManager ??= new BatteryManager(Context));

        /// <summary>
        /// <c>navigator.vibrate(pattern)</c> (Vibration API): there is no vibrator, so nothing happens. True when the user has interacted
        /// with the page, which the specification asks for before a vibration is accepted.
        /// </summary>
        public virtual partial bool Vibrate(Union<uint, IReadOnlyList<uint>> pattern) => Context.Dom?.Activation.HasSticky ?? false;
    }

    public partial class WorkerNavigator
    {
        /// <summary><c>navigator.connection</c>.</summary>
        public virtual partial NetworkInformation Connection => Context.NetworkInformation ??= new NetworkInformation(Context);

        /// <summary><c>navigator.deviceMemory</c>.</summary>
        public virtual partial double DeviceMemory => Context.ReportedDeviceMemory;
    }

    public partial class Window
    {
        /// <summary>The prefixed name of <see cref="RequestAnimationFrame"/>.</summary>
        public virtual partial uint WebkitRequestAnimationFrame(FrameRequestCallback callback) => RequestAnimationFrame(callback);

        /// <summary>The prefixed name of <see cref="CancelAnimationFrame"/>.</summary>
        public virtual partial void WebkitCancelAnimationFrame(uint handle) => CancelAnimationFrame(handle);
    }

    public partial class HTMLMediaElement
    {
        /// <summary><c>srcObject</c> (HTML §4.8.11.2): null. There are no media streams, so nothing else can be assigned.</summary>
        public virtual partial Union<Media.MediaSource, Files.Blob>? SrcObject
        {
            get => null;
            set
            {
                if (value is not null)
                {
                    throw WebErrors.TypeError("Failed to set 'srcObject' on 'HTMLMediaElement': The provided value is not of type 'MediaStream'.");
                }
            }
        }
    }
}

namespace RecursiveAI.OneWebRuntime.Dom
{
    public partial class Document
    {
        /// <summary><c>document.prerendering</c>: false, no document is prerendered.</summary>
        public virtual partial bool Prerendering => false;

        /// <summary><c>document.pictureInPictureEnabled</c>: false, there is no picture-in-picture window.</summary>
        public virtual partial bool PictureInPictureEnabled => false;

        /// <summary><c>document.exitPictureInPicture()</c>: rejects, as no element is in picture-in-picture.</summary>
        public virtual partial Task ExitPictureInPicture() =>
            Hosting.Refused.With<bool>(new DomException("There is no Picture-in-Picture element in this document.", "InvalidStateError"));
    }
}
