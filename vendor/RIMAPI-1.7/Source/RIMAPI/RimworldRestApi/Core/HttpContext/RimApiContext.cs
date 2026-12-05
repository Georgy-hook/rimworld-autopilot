using System;
using System.Collections.Specialized;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RIMAPI.Http
{
    /// <summary>
    /// Server-agnostic HTTP context passed to controllers, routers and extensions.
    /// <para>Concrete implementations wrap the underlying HTTP server (System.Net.HttpListener on
    /// RimWorld 1.5/1.6, Watson on RimWorld 1.7), so the rest of RIMAPI never depends on it.</para>
    /// </summary>
    public abstract class RimApiContext
    {
        public abstract RimApiRequest Request { get; }
        public abstract RimApiResponse Response { get; }
    }

    /// <summary>
    /// Incoming HTTP request. Member names mirror System.Net.HttpListenerRequest.
    /// </summary>
    public abstract class RimApiRequest
    {
        /// <summary>HTTP method in upper case, e.g. "GET".</summary>
        public abstract string HttpMethod { get; }

        /// <summary>Absolute request URL including the query string.</summary>
        public abstract Uri Url { get; }

        public abstract NameValueCollection QueryString { get; }

        public abstract NameValueCollection Headers { get; }

        public abstract bool HasEntityBody { get; }

        /// <summary>Read the whole request body (Content-Length or chunked); empty if there is none.</summary>
        public abstract Task<byte[]> ReadBodyBytesAsync();

        public abstract Encoding ContentEncoding { get; }
    }

    /// <summary>
    /// Outgoing HTTP response. Either send a whole body once with <see cref="SendAsync"/>,
    /// or set <see cref="SendChunked"/> and stream with <see cref="WriteChunkAsync"/> until <see cref="Close"/>.
    /// </summary>
    public abstract class RimApiResponse
    {
        private readonly TaskCompletionSource<bool> _completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public abstract int StatusCode { get; set; }

        public abstract string StatusDescription { get; set; }

        public abstract string ContentType { get; set; }

        /// <summary>Response headers; must be set before anything is sent.</summary>
        public abstract NameValueCollection Headers { get; }

        /// <summary>Use chunked transfer encoding (required for server-sent events).</summary>
        public abstract bool SendChunked { get; set; }

        /// <summary>Completes once the response has been sent, closed or aborted.</summary>
        public Task Completion => _completion.Task;

        public bool IsCompleted => _completion.Task.IsCompleted;

        // 0: open, 1: streaming, 2: finishing/closed. Never write a second response
        // if a handler throws after a send starts, even while the send is in flight.
        private int _writeState;
        private int _aborted;
        internal bool HasStarted => Volatile.Read(ref _writeState) != 0 || IsCompleted;
        internal string WriteStage { get; set; } = "write";

        protected void BeginSend()
        {
            if (Interlocked.CompareExchange(ref _writeState, 2, 0) != 0)
                throw new InvalidOperationException("Response already started.");
        }

        protected void BeginChunk()
        {
            if (Interlocked.CompareExchange(ref _writeState, 1, 0) == 2)
                throw new ObjectDisposedException(nameof(RimApiResponse));
        }

        protected bool BeginClose() => Interlocked.Exchange(ref _writeState, 2) != 2;

        protected bool BeginAbort()
        {
            Interlocked.Exchange(ref _writeState, 2);
            return !IsCompleted && Interlocked.Exchange(ref _aborted, 1) == 0;
        }

        /// <summary>Send the whole body (Content-Length is set automatically) and finish the response.</summary>
        public abstract Task SendAsync(byte[] body);

        /// <summary>Write one chunk of a chunked response; throws IOException if the client is gone.</summary>
        public abstract Task WriteChunkAsync(byte[] chunk);

        /// <summary>Finish the response; sends an empty body if nothing was sent yet.</summary>
        public abstract void Close();

        /// <summary>Drop the connection without finishing the response.</summary>
        public abstract void Abort();

        protected void MarkCompleted()
        {
            _completion.TrySetResult(true);
        }
    }

    /// <summary>
    /// An HTTP server that hands every incoming request to RIMAPI as a <see cref="RimApiContext"/>.
    /// </summary>
    public interface IRimApiHttpTransport : IDisposable
    {
        bool IsRunning { get; }
        object Snapshot();
        void Pump();

        /// <summary>Start listening; <paramref name="onRequest"/> is invoked on a background thread.</summary>
        void Start(Action<RimApiContext> onRequest);
    }

    internal static class LoopbackBinding
    {
        // Do not resolve arbitrary hostnames or translate wildcard addresses for either server.
        internal static string Host(string configured)
        {
            string host = configured?.Trim();
            if (string.IsNullOrEmpty(host) || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
                return "localhost";
            if (host == "127.0.0.1")
                return host;
            if (host == "::1" || host == "[::1]")
                return "::1";
            throw new ArgumentException("RIMAPI requires a loopback binding (localhost, 127.0.0.1 or ::1).");
        }

        internal static string UriHost(string host) => host == "::1" ? "[::1]" : host;
    }
}
