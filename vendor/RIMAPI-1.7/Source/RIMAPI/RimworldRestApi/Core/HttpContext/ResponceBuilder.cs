using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using Verse;
using RIMAPI.Http;

namespace RIMAPI.Core
{
    public class SnakeCaseContractResolver : DefaultContractResolver
    {
        protected override string ResolvePropertyName(string propertyName)
        {
            return ConvertToSnakeCase(propertyName);
        }

        private string ConvertToSnakeCase(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;

            var result = new StringBuilder();
            result.Append(char.ToLower(input[0]));

            for (int i = 1; i < input.Length; i++)
            {
                if (char.IsUpper(input[i]))
                {
                    result.Append('_');
                    result.Append(char.ToLower(input[i]));
                }
                else
                {
                    result.Append(input[i]);
                }
            }

            return result.ToString();
        }
    }

    // ApiResult classes for standardized responses
    public class ApiResult<T>
    {
        public bool Success { get; set; }
        public T Data { get; set; }
        public List<string> Errors { get; set; } = new List<string>();
        public List<string> Warnings { get; set; } = new List<string>();
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        public static ApiResult<T> Ok(T data) => new ApiResult<T> { Success = true, Data = data };

        public static ApiResult<T> Fail(string error) =>
            new ApiResult<T> { Success = false, Errors = { error } };

        /// <summary>Fail with a message that maps to HTTP 400 (it contains "validation").</summary>
        public static ApiResult<T> ValidationFail(string reason) =>
            Fail($"Request validation failed: {reason}");

        public static ApiResult<T> Partial(T data, IEnumerable<string> warnings) =>
            new ApiResult<T>
            {
                Success = true,
                Data = data,
                Warnings = warnings.ToList(),
            };
    }

    public class ApiResult
    {
        public bool Success { get; set; }
        public List<string> Errors { get; set; } = new List<string>();
        public List<string> Warnings { get; set; } = new List<string>();
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        public static ApiResult Ok() => new ApiResult { Success = true };

        public static ApiResult Fail(string error) =>
            new ApiResult { Success = false, Errors = { error } };

        /// <summary>Fail with a message that maps to HTTP 400 (it contains "validation").</summary>
        public static ApiResult ValidationFail(string reason) =>
            Fail($"Request validation failed: {reason}");

        public static ApiResult Unimplemented() =>
            new ApiResult { Success = false, Errors = { "Not implemented" } };

        public static ApiResult Partial(IEnumerable<string> warnings) =>
            new ApiResult { Success = true, Warnings = warnings.ToList() };
    }

    public static class ResponseBuilder
    {
        private static readonly AsyncLocal<string> _request = new AsyncLocal<string>();
        private static long _requestSequence;

        internal static IDisposable BeginRequest(string method, string path)
        {
            var previous = _request.Value;
            // No query string or request body: diagnostics must not disclose payloads.
            _request.Value = $"request={Interlocked.Increment(ref _requestSequence)} {method} {path}";
            return new RequestScope(previous);
        }

        private sealed class RequestScope : IDisposable
        {
            private readonly string previous;
            public RequestScope(string previous) { this.previous = previous; }
            public void Dispose() { _request.Value = previous; }
        }

        internal static string WriteFailureKind(Exception error)
        {
            for (var current = error; current != null; current = current.InnerException)
            {
                if (current is SocketException socket
                    && (socket.SocketErrorCode == SocketError.ConnectionReset
                        || socket.SocketErrorCode == SocketError.ConnectionAborted
                        || socket.SocketErrorCode == SocketError.Shutdown))
                    return "client_disconnected";
                if (current is HttpListenerException listener
                    && (listener.ErrorCode == 64 || listener.ErrorCode == 995 || listener.ErrorCode == 1229))
                    return "client_disconnected";
                if (current is ObjectDisposedException) return "response_closed";
            }
            return "response_write_failed";
        }

        private static void AbortResponse(RimApiResponse response)
        {
            try { response.Abort(); }
            catch (Exception ex) { LogApi.Warning($"Response abort failed: {ex.GetType().Name}"); }
        }

        private static readonly JsonSerializerSettings _jsonSettings = new JsonSerializerSettings
        {
            ContractResolver = new SnakeCaseContractResolver(),
            NullValueHandling = NullValueHandling.Ignore,
            Formatting = Formatting.None,
        };

        // Legacy methods for backward compatibility
        public static async Task Success(RimApiResponse response, object data)
        {
            await WriteResponse(response, HttpStatusCode.OK, data);
        }

        public static async Task Error(
            RimApiResponse response,
            HttpStatusCode statusCode,
            string message
        )
        {
            LogApi.Warning($"API Error {statusCode}: {message}");
            await WriteResponse(response, statusCode, new { error = message });
        }

        // New methods with ApiResult
        public static async Task SendApiResult<T>(
            RimApiResponse response,
            ApiResult<T> result
        )
        {
            var statusCode = DetermineStatusCode(result);
            await WriteResponse(response, statusCode, result);
        }

        public static async Task SendApiResult(RimApiResponse response, ApiResult result)
        {
            var statusCode = DetermineStatusCode(result);
            await WriteResponse(response, statusCode, result);
        }

        // Convenience methods for common scenarios
        public static async Task SendSuccess<T>(RimApiResponse response, T data)
        {
            await SendApiResult(response, ApiResult<T>.Ok(data));
        }

        public static async Task SendSuccess(RimApiResponse response)
        {
            await SendApiResult(response, ApiResult.Ok());
        }

        public static async Task SendError(
            RimApiResponse response,
            HttpStatusCode statusCode,
            string errorMessage
        )
        {
            var result = ApiResult.Fail(errorMessage);
            await WriteResponse(response, statusCode, result);
        }

        public static async Task SendValidationError(
            RimApiResponse response,
            IEnumerable<string> errors
        )
        {
            var result = new ApiResult { Success = false, Errors = errors.ToList() };
            await SendApiResult(response, result);
        }

        public static async Task SendPartialSuccess<T>(
            RimApiResponse response,
            T data,
            IEnumerable<string> warnings
        )
        {
            var result = ApiResult<T>.Partial(data, warnings);
            await SendApiResult(response, result);
        }

        private static HttpStatusCode DetermineStatusCode<T>(ApiResult<T> result)
        {
            if (result.Success)
            {
                if (result.Warnings?.Any() == true)
                    return HttpStatusCode.OK; // 200 with warnings
                return HttpStatusCode.OK; // 200
            }
            else
            {
                if (result.Errors?.Any(e => e.Contains("not found")) == true)
                    return HttpStatusCode.NotFound; // 404
                if (result.Errors?.Any(e => e.Contains("unauthorized")) == true)
                    return HttpStatusCode.Unauthorized; // 401
                if (result.Errors?.Any(e => e.Contains("validation")) == true)
                    return HttpStatusCode.BadRequest; // 400

                return HttpStatusCode.InternalServerError; // 500
            }
        }

        private static HttpStatusCode DetermineStatusCode(ApiResult result)
        {
            if (result.Success)
            {
                if (result.Warnings?.Any() == true)
                    return HttpStatusCode.OK;
                return HttpStatusCode.OK;
            }
            else
            {
                if (result.Errors?.Any(e => e.Contains("not found")) == true)
                    return HttpStatusCode.NotFound;
                if (result.Errors?.Any(e => e.Contains("unauthorized")) == true)
                    return HttpStatusCode.Unauthorized;
                if (result.Errors?.Any(e => e.Contains("validation")) == true)
                    return HttpStatusCode.BadRequest;

                return HttpStatusCode.InternalServerError;
            }
        }

        private static async Task WriteResponse(
            RimApiResponse response,
            HttpStatusCode statusCode,
            object data
        )
        {
            string json;
            try { json = JsonConvert.SerializeObject(data, _jsonSettings); }
            catch (Exception ex)
            {
                // Serialization is the only failure before committing any headers or body.
                LogApi.Error($"{DateTime.UtcNow:O} {_request.Value ?? "request=unbound"} stage=serialize: {ex.GetType().Name}");
                statusCode = HttpStatusCode.InternalServerError;
                json = "{\"success\":false,\"errors\":[\"response_serialization_failed\"]}";
            }
            await SendBuffer(response, Encoding.UTF8.GetBytes(json), "application/json; charset=utf-8", statusCode);
        }

        private static async Task SendBuffer(RimApiResponse response, byte[] buffer,
            string contentType, HttpStatusCode statusCode)
        {
            if (response.HasStarted)
            {
                LogApi.Warning($"{_request.Value ?? "request=unbound"} second response suppressed");
                return;
            }
            string stage = "headers";
            try
            {
                response.StatusCode = (int)statusCode;
                response.ContentType = contentType;
                stage = "write";
                await response.SendAsync(buffer);
            }
            catch (Exception ex)
            {
                var kind = WriteFailureKind(ex);
                if (stage == "write") stage = response.WriteStage;
                var detail = $"{DateTime.UtcNow:O} {_request.Value ?? "request=unbound"} stage={stage} "
                    + $"status={(int)statusCode} bytes={buffer.Length} kind={kind}: {ex.GetType().Name}";
                if (kind == "response_write_failed") LogApi.Error(detail);
                else LogApi.Warning(detail);
                // The action may already have executed. Never retry its response,
                // rewrite committed headers, or imply a safe action replay.
                AbortResponse(response);
            }
        }

        // Helper method for sending raw JSON (for SSE or special cases)
        public static async Task SendRawJson(
            RimApiResponse response,
            string json,
            HttpStatusCode statusCode = HttpStatusCode.OK
        )
        {
            await SendBuffer(response, Encoding.UTF8.GetBytes(json), "application/json; charset=utf-8", statusCode);
        }

        // Helper method for sending plain text
        public static async Task SendPlainText(
            RimApiResponse response,
            string text,
            HttpStatusCode statusCode = HttpStatusCode.OK
        )
        {
            await SendBuffer(response, Encoding.UTF8.GetBytes(text), "text/plain; charset=utf-8", statusCode);
        }
    }

    // Extension methods for easier response building in controllers
    public static class ResponseBuilderExtensions
    {
        public static async Task SendJsonResponse<T>(
            this RimApiContext context,
            ApiResult<T> result
        )
        {
            // Apply generic filtering if success and query parameters are present
            if (result.Success && result.Data != null && context.Request.QueryString.Count > 0)
            {
                try
                {
                    result.Data = (T)QueryFilter.ApplyToResult(result.Data, context.Request.QueryString);
                }
                catch (Exception ex)
                {
                    LogApi.Warning($"Failed to apply query filters: {ex.Message}");
                    result.Warnings.Add($"Filtering failed: {ex.Message}");
                }
            }
            await ResponseBuilder.SendApiResult(context.Response, result);
        }

        public static async Task SendJsonResponse(
            this RimApiContext context,
            ApiResult result
        )
        {
            await ResponseBuilder.SendApiResult(context.Response, result);
        }

        public static async Task SendSuccess<T>(this RimApiContext context, T data)
        {
            await ResponseBuilder.SendSuccess(context.Response, data);
        }

        public static async Task SendSuccess(this RimApiContext context)
        {
            await ResponseBuilder.SendSuccess(context.Response);
        }

        public static async Task SendError(
            this RimApiContext context,
            HttpStatusCode statusCode,
            string errorMessage
        )
        {
            await ResponseBuilder.SendError(context.Response, statusCode, errorMessage);
        }

        public static async Task SendValidationError(
            this RimApiContext context,
            IEnumerable<string> errors
        )
        {
            await ResponseBuilder.SendValidationError(context.Response, errors);
        }

        public static async Task SendPartialSuccess<T>(
            this RimApiContext context,
            T data,
            IEnumerable<string> warnings
        )
        {
            await ResponseBuilder.SendPartialSuccess(context.Response, data, warnings);
        }
    }
}
