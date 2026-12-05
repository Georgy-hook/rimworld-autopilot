using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace RIMAPI.Core
{
    // The accept loop owns transport only. Recovery never replays a request,
    // drains the gameplay queue, loads a game, or creates a second listener.
    internal sealed class ApiListenerTransport : IDisposable
    {
        private readonly HttpListener listener;
        private readonly Action<HttpListenerContext> enqueue;
        private readonly Action<string> warning;
        private readonly Func<DateTime> clock;
        private readonly object gate=new object();
        private volatile bool requested;
        private bool disposed;
        private Task loop;
        private DateTime retryAt;
        private string pendingFault,lastFault;
        private int starts,failures;
#if LAYA_COMBAT_LAB
        private int interrupt;
        internal void QueueLabInterruption()=>Interlocked.Exchange(ref interrupt,1);
#endif
        internal ApiListenerTransport(HttpListener listener,Action<HttpListenerContext> enqueue,
            Action<string> warning,Func<DateTime> clock=null)
        {this.listener=listener;this.enqueue=enqueue;this.warning=warning;this.clock=clock ?? (()=>DateTime.UtcNow);}
        internal bool IsRunning
        {get{lock(gate)return requested && !disposed && listener.IsListening && loop!=null && !loop.IsCompleted;}}
        internal object Snapshot()
        {lock(gate)return new{requested,disposed,listening=!disposed && listener.IsListening,accept_loop_active=loop!=null && !loop.IsCompleted,
            starts,failures,last_fault=lastFault,retry_at_utc=retryAt,meaning="Transport status only; not native game/director readiness."};}
        internal void Start()
        {
            lock(gate)
            {
                if(disposed)throw new ObjectDisposedException(nameof(ApiListenerTransport));
                if(requested)return;
                listener.Start();requested=true;StartLoop();
            }
        }
        private void StartLoop(){starts++;loop=Listen();}
        private async Task Listen()
        {
            while(requested)
            {
                try
                {
                    var context=await listener.GetContextAsync().ConfigureAwait(false);
                    lock(gate)
                    {
                        if(requested && !disposed)enqueue(context);
                        else
                        {
                            try { context.Response.Abort(); }
                            catch (Exception ex) { warning("late response abort: " + ex.GetType().Name); }
                        }
                    }
                }
                catch(Exception ex)
                {
                    lock(gate)
                    {
                        if(requested && !disposed)
                        {
                            failures++;lastFault=clock().ToString("O")+" accept "+ex.GetType().Name+": "+ex.Message;
                            pendingFault=lastFault;retryAt=clock().AddSeconds(1);
                        }
                    }
                    return; // Main-thread Pump re-arms only this loop, after backoff.
                }
            }
        }
        internal void Pump()
        {
            string fault=null;
            lock(gate)
            {
                if(!requested || disposed)return;
#if LAYA_COMBAT_LAB
                if(Interlocked.Exchange(ref interrupt,0)==1)listener.Stop();
#endif
                fault=pendingFault;pendingFault=null;
                if((loop==null || loop.IsCompleted) && clock()>=retryAt)
                {
                    try
                    {
                        if(!listener.IsListening)listener.Start();
                        StartLoop();
                    }
                    catch(Exception ex)
                    {
                        failures++;retryAt=clock().AddSeconds(1);
                        lastFault=clock().ToString("O")+" rebind "+ex.GetType().Name+": "+ex.Message;
                        fault=lastFault;
                    }
                }
            }
            if(fault!=null)warning(fault); // Visible even when optional API logging is disabled.
        }
        public void Dispose()
        {
            lock(gate)
            {
                if(disposed)return;
                requested=false;disposed=true;
                try{if(listener.IsListening)listener.Stop();}finally{listener.Close();}
            }
        }
    }
}
