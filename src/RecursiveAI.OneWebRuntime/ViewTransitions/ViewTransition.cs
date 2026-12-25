using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.ViewTransitions
{
    /// <summary>
    /// <c>ViewTransition</c> (CSS View Transitions). Every transition is skipped, which the specification allows at any time: the update
    /// callback runs in a task of its own, <c>ready</c> rejects with an <c>AbortError</c> and <c>finished</c> follows the callback.
    /// </summary>
    public partial class ViewTransition
    {
        private readonly TaskCompletionSource _updated = new(ImmediatePromiseState.Instance);
        private readonly TaskCompletionSource _ready = new(ImmediatePromiseState.Instance);
        private readonly TaskCompletionSource _finished = new(ImmediatePromiseState.Instance);
        private ViewTransitionTypeSet _types = null!;
        private Document _document = null!;

        internal static ViewTransition Start(Document document, ScriptingContext context, ViewTransitionUpdateCallback? update, IReadOnlyList<string>? types)
        {
            var transition = new ViewTransition { _document = document, _types = ViewTransitionTypeSet.Make(types) };
            transition._ready.SetException(new DomException("The view transition was skipped.", "AbortError"));

            // Skipping is how a transition normally ends here, so a page that ignores these two is not told of an unhandled rejection.
            _ = transition._ready.Task.Exception;
            context.Loop.QueueTask(TaskSource.DomManipulation, () => transition.Update(update));
            return transition;
        }

        private async void Update(ViewTransitionUpdateCallback? update)
        {
            try
            {
                if (update is not null)
                {
                    await update().ConfigureAwait(true);
                }

                _updated.SetResult();
                End();
                _finished.SetResult();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _updated.SetException(e);
                End();
                _finished.SetException(e);
                _ = _finished.Task.Exception;
            }
        }

        private void End() => _document.EndViewTransition(this);

        /// <summary><c>updateCallbackDone</c>: the outcome of the update callback.</summary>
        public virtual partial Task UpdateCallbackDone => _updated.Task;

        /// <summary><c>ready</c>: rejects, as the transition is skipped.</summary>
        public virtual partial Task Ready => _ready.Task;

        /// <summary><c>finished</c>.</summary>
        public virtual partial Task Finished => _finished.Task;

        /// <summary><c>types</c>.</summary>
        public virtual partial ViewTransitionTypeSet Types => _types;

        /// <summary><c>transitionRoot</c>: the document element.</summary>
        public virtual partial Element TransitionRoot => _document.DocumentElement!;

        /// <summary><c>skipTransition()</c>: nothing, it is skipped already.</summary>
        public virtual partial void SkipTransition()
        {
        }

        /// <summary><c>waitUntil(promise)</c>: nothing, a skipped transition has no animation to hold.</summary>
        public virtual partial void WaitUntil(Task<object?> promise)
        {
        }
    }

    /// <summary><c>ViewTransitionTypeSet</c>: the types of a transition, a set of strings.</summary>
    public partial class ViewTransitionTypeSet
    {
        private readonly List<string> _values = [];
        private readonly HashSet<string> _set = new(StringComparer.Ordinal);

        internal static ViewTransitionTypeSet Make(IReadOnlyList<string>? types)
        {
            var set = new ViewTransitionTypeSet();
            foreach (string type in types ?? [])
            {
                set.Add(type);
            }

            return set;
        }

        /// <summary><c>size</c>.</summary>
        public virtual partial uint Size => (uint)_values.Count;

        /// <summary><c>has(value)</c>.</summary>
        public virtual partial bool Has(string value) => _set.Contains(value);

        /// <summary><c>values()</c>: in the order added.</summary>
        public virtual partial IEnumerable<string> Values() => _values;

        /// <summary><c>add(value)</c>.</summary>
        public virtual partial ViewTransitionTypeSet Add(string value)
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_set.Add(value))
            {
                _values.Add(value);
            }

            return this;
        }

        /// <summary><c>delete(value)</c>.</summary>
        public virtual partial bool Delete(string value)
        {
            if (!_set.Remove(value))
            {
                return false;
            }

            _values.Remove(value);
            return true;
        }

        /// <summary><c>clear()</c>.</summary>
        public virtual partial void Clear()
        {
            _set.Clear();
            _values.Clear();
        }
    }
}

namespace RecursiveAI.OneWebRuntime.Dom
{
    public partial class Document
    {
        private ViewTransitions.ViewTransition? _viewTransition;

        /// <summary><c>document.activeViewTransition</c>: the transition whose update has not finished.</summary>
        public virtual partial ViewTransitions.ViewTransition? ActiveViewTransition => _viewTransition;

        /// <summary><c>document.startViewTransition(callbackOptions)</c>: runs the update without an animation; see <see cref="ViewTransitions.ViewTransition"/>.</summary>
        public virtual partial ViewTransitions.ViewTransition StartViewTransition(Union<ViewTransitions.ViewTransitionUpdateCallback, ViewTransitions.StartViewTransitionOptions>? callbackOptions)
        {
            var options = callbackOptions is { Is2: true } o ? o.As2() : null;
            var update = callbackOptions is { Is1: true } u ? u.As1() : options?.Update;
            var context = Ctx.Scripting ?? throw new DomException("The document has no script environment.", "InvalidStateError");
            return _viewTransition = ViewTransitions.ViewTransition.Start(this, context, update, options?.Types);
        }

        internal void EndViewTransition(ViewTransitions.ViewTransition transition)
        {
            if (ReferenceEquals(_viewTransition, transition))
            {
                _viewTransition = null;
            }
        }
    }
}
