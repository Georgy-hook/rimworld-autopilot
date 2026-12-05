using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RIMAPI.Http;

namespace RIMAPI.Core
{
    // Network callbacks only enqueue. The game's Update owns dispatch and async
    // continuations, including a controller resuming after a slow request-body read.
    internal sealed class GameThreadRequestQueue : SynchronizationContext, IDisposable
    {
        private readonly object _gate = new object();
        private readonly Queue<RimApiContext> _requests = new Queue<RimApiContext>();
        private readonly HashSet<RimApiContext> _pending = new HashSet<RimApiContext>();
        private readonly Queue<Action> _continuations = new Queue<Action>();
        private bool _disposed;

        internal void Enqueue(RimApiContext context)
        {
            lock (_gate)
            {
                if (!_disposed)
                {
                    _pending.Add(context);
                    _requests.Enqueue(context);
                    _ = ForgetOnCompletion(context);
                    return;
                }
            }
            context.Response.Abort();
        }

        private async Task ForgetOnCompletion(RimApiContext context)
        {
            // Handler return is not completion: it may have handed its context to
            // a deferred game action or to SSE. Only the transport response knows.
            await context.Response.Completion.ConfigureAwait(false);
            lock (_gate)
                _pending.Remove(context);
        }

        public override SynchronizationContext CreateCopy() => this;

        public override void Post(SendOrPostCallback callback, object state)
        {
            lock (_gate)
            {
                if (!_disposed)
                    _continuations.Enqueue(() => callback(state));
            }
        }

        internal void Pump(Func<RimApiContext, Task> route)
        {
            // Limit work per frame. Dequeue only the head, so arrivals during dispatch
            // cannot jump ahead of an older request that did not fit in this frame.
            int callbacks, requests;
            lock (_gate)
            {
                callbacks = Math.Min(32, _continuations.Count);
                requests = Math.Min(10, _requests.Count);
            }
            if (requests == 0 && callbacks == 0)
                return;

            var previous = Current;
            try
            {
                SetSynchronizationContext(this);
                for (int i = 0; i < callbacks; i++)
                {
                    Action callback;
                    lock (_gate)
                    {
                        if (_disposed)
                            return;
                        callback = _continuations.Dequeue();
                    }
                    callback();
                }
                for (int i = 0; i < requests; i++)
                {
                    RimApiContext context;
                    lock (_gate)
                    {
                        if (_disposed)
                            return;
                        context = _requests.Dequeue();
                    }
                    if (!context.Response.IsCompleted)
                        _ = route(context);
                }
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public void Dispose()
        {
            List<RimApiContext> pending;
            lock (_gate)
            {
                if (_disposed)
                    return;
                _disposed = true;
                pending = new List<RimApiContext>(_pending);
                _pending.Clear();
                _continuations.Clear();
                _requests.Clear();
            }
            // Release both not-yet-dispatched and deferred/in-flight callbacks.
            // Closing an unsent response would manufacture an empty HTTP 200.
            foreach (var context in pending)
                context.Response.Abort();
        }
    }
}
