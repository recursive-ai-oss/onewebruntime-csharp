using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Speech
{
    /// <summary>
    /// <c>SpeechSynthesis</c> (Web Speech): there are no voices, so what is asked to be spoken ends in a
    /// <c>synthesis-unavailable</c> error.
    /// </summary>
    public partial class SpeechSynthesis
    {
        private readonly ScriptingContext? _context;
        private bool _paused;

        internal SpeechSynthesis(ScriptingContext context)
            : this() => _context = context;

        /// <summary><c>pending</c>: false.</summary>
        public virtual partial bool Pending => false;

        /// <summary><c>speaking</c>: false.</summary>
        public virtual partial bool Speaking => false;

        /// <summary><c>paused</c>.</summary>
        public virtual partial bool Paused => _paused;

        /// <summary><c>speak(utterance)</c>: fires <c>error</c> at the utterance.</summary>
        public virtual partial void Speak(SpeechSynthesisUtterance utterance)
        {
            ArgumentNullException.ThrowIfNull(utterance);
            if (_context is { } context)
            {
                context.Loop.QueueTask(TaskSource.DomManipulation, () => utterance.DispatchEventReportingErrors(
                    new SpeechSynthesisErrorEvent("error", new SpeechSynthesisErrorEventInit { Utterance = utterance, Error = SpeechSynthesisErrorCode.SynthesisUnavailable }), context.Loop));
            }
        }

        /// <summary><c>cancel()</c>: nothing is queued.</summary>
        public virtual partial void Cancel()
        {
        }

        /// <summary><c>pause()</c>.</summary>
        public virtual partial void Pause() => _paused = true;

        /// <summary><c>resume()</c>.</summary>
        public virtual partial void Resume() => _paused = false;

        /// <summary><c>getVoices()</c>: none.</summary>
        public virtual partial IReadOnlyList<SpeechSynthesisVoice> GetVoices() => [];
    }

    /// <summary><c>SpeechSynthesisUtterance</c> (Web Speech).</summary>
    public partial class SpeechSynthesisUtterance
    {
        private partial void Construct(string? text) => Text = text ?? "";

        private string _text = "";

        /// <summary><c>text</c>.</summary>
        public virtual partial string Text
        {
            get => _text;
            set => _text = value;
        }

        private string _lang = "";

        /// <summary><c>lang</c>.</summary>
        public virtual partial string Lang
        {
            get => _lang;
            set => _lang = value;
        }

        private SpeechSynthesisVoice? _voice;

        /// <summary><c>voice</c>: there is none to set.</summary>
        public virtual partial SpeechSynthesisVoice? Voice
        {
            get => _voice;
            set => _voice = value;
        }

        private float _volume = 1;

        /// <summary><c>volume</c>, 1 unless set.</summary>
        public virtual partial float Volume
        {
            get => _volume;
            set => _volume = value;
        }

        private float _rate = 1;

        /// <summary><c>rate</c>, 1 unless set.</summary>
        public virtual partial float Rate
        {
            get => _rate;
            set => _rate = value;
        }

        private float _pitch = 1;

        /// <summary><c>pitch</c>, 1 unless set.</summary>
        public virtual partial float Pitch
        {
            get => _pitch;
            set => _pitch = value;
        }
    }

    /// <summary><c>SpeechSynthesisEvent</c> (Web Speech).</summary>
    public partial class SpeechSynthesisEvent
    {
        private SpeechSynthesisEventInit _init = null!;

        private partial void Construct(string type, SpeechSynthesisEventInit eventInitDict) => Initialize(type, eventInitDict);

        private protected void Initialize(string type, SpeechSynthesisEventInit init)
        {
            ArgumentNullException.ThrowIfNull(type);
            ArgumentNullException.ThrowIfNull(init);
            Inner = new OneHtml.Events.DomEvent(type, init.Bubbles, init.Cancelable, init.Composed);
            Inner.HostData = this;
            _init = init;
        }

        /// <summary><c>utterance</c>.</summary>
        public virtual partial SpeechSynthesisUtterance Utterance => _init.Utterance;

        /// <summary><c>charIndex</c>.</summary>
        public virtual partial uint CharIndex => _init.CharIndex;

        /// <summary><c>charLength</c>.</summary>
        public virtual partial uint CharLength => _init.CharLength;

        /// <summary><c>elapsedTime</c>.</summary>
        public virtual partial float ElapsedTime => _init.ElapsedTime;

        /// <summary><c>name</c>.</summary>
        public virtual partial string Name => _init.Name;
    }

    /// <summary><c>SpeechSynthesisErrorEvent</c> (Web Speech).</summary>
    public partial class SpeechSynthesisErrorEvent
    {
        private SpeechSynthesisErrorCode _error;

        private partial void Construct(string type, SpeechSynthesisErrorEventInit eventInitDict)
        {
            Initialize(type, eventInitDict);
            _error = eventInitDict.Error;
        }

        /// <summary><c>error</c>.</summary>
        public virtual partial SpeechSynthesisErrorCode Error => _error;
    }
}

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class Window
    {
        private Speech.SpeechSynthesis? _speechSynthesis;

        /// <summary><c>speechSynthesis</c>.</summary>
        public virtual partial Speech.SpeechSynthesis SpeechSynthesis => _speechSynthesis ??= new Speech.SpeechSynthesis(Scripting);
    }
}
