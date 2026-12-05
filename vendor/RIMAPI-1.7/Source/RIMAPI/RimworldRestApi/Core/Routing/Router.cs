using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using RIMAPI.Http;

namespace RIMAPI.Core
{
    public class Router
    {
        private readonly List<Route> _routes;
        private readonly HashSet<string> _allowedOrigins;

        // Store route parameters per request
        private readonly Dictionary<
            RimApiContext,
            Dictionary<string, string>
        > _routeParameters;

        public Router()
        {
            _routes = new List<Route>();
            _allowedOrigins = null;
            _routeParameters = new Dictionary<RimApiContext, Dictionary<string, string>>();
        }

        public void AddRoute(string method, string path, Func<RimApiContext, Task> handler)
        {
            _routes.Add(new Route(method, path, handler));
            LogApi.Message($"Add route: {path}", LoggingLevels.DEBUG);
        }

        public void ClearRoutes()
        {
            _routes.Clear();
            LogApi.Message("All routes cleared");
        }

        public IEnumerable<(string Method, string Path)> GetRegisteredRoutes()
        {
            return _routes.Select(r => (r.Method, r.PathPattern));
        }

        public async Task RouteRequest(RimApiContext context)
        {
            var request = context.Request;
            var response = context.Response;

            var path = NormalizePath(request.Url.AbsolutePath);
            var method = request.HttpMethod?.ToUpperInvariant() ?? "GET";

            using (ResponseBuilder.BeginRequest(method, path))
            {
                LogApi.Info($"Routing {method} {path}");

                if (method == "OPTIONS")
                {
                    CorsUtil.WritePreflight(context);
                    return;
                }

                CorsUtil.WriteCors(request, response, _allowedOrigins);

                var matchMethod = method == "HEAD" ? "GET" : method;
                var routeMatch = FindMatchingRoute(matchMethod, path);
                if (routeMatch != null)
                {
                    await ExecuteRouteHandler(routeMatch, context);
                    return;
                }

                await HandleNoRouteFound(context, method, path);
            }
        }

        private RouteMatch FindMatchingRoute(string method, string path)
        {
            foreach (var route in _routes)
            {
                if (route.Method != method)
                    continue;

                var match = route.Pattern.Match(path);
                if (match.Success)
                {
                    // Extract route parameters
                    var parameters = new Dictionary<string, string>();
                    foreach (var groupName in route.Pattern.GetGroupNames())
                    {
                        if (groupName.StartsWith("param_") && match.Groups[groupName].Success)
                        {
                            var paramName = groupName.Substring(6); // Remove "param_" prefix
                            parameters[paramName] = match.Groups[groupName].Value;
                        }
                    }

                    return new RouteMatch(route, parameters);
                }
            }

            return null;
        }

        private async Task ExecuteRouteHandler(RouteMatch routeMatch, RimApiContext context)
        {
            var route = routeMatch.Route;
            LogApi.Info($"Route matched: {route.Method} {route.PathPattern}");

            try
            {
                // Store route parameters for this request
                lock (_routeParameters)
                {
                    _routeParameters[context] = routeMatch.Parameters;
                }

                await route.Handler(context);
            }
            catch (Exception ex)
            {
                // Do not turn arbitrary IO, cancellations or disposed game objects
                // into a silent disconnect (which would also leave Watson waiting).
                if (ResponseBuilder.WriteFailureKind(ex) == "client_disconnected")
                {
                    LogApi.Warning($"Client disconnected from {route.PathPattern}");
                    context.Response.Abort();
                    return;
                }

                // 2. Log the actual error
                LogApi.Error($"Error in route handler {route.Method} {route.PathPattern}: {ex.GetType().Name}");

                // 3. SAFE ERROR RESPONDING
                // If this is an SSE stream, headers are already sent. 
                // Writing JSON now will throw "Cannot be changed after headers are sent".
                bool isSse = context.Response.ContentType == "text/event-stream";

                if (context.Response.HasStarted || isSse)
                {
                    LogApi.Warning("Aborting failed handler without replacing a started response.");
                    context.Response.Abort();
                    return;
                }

                try
                {
                    // Only try to send JSON error if we haven't started responding yet
                    CorsUtil.WriteCors(context.Request, context.Response, _allowedOrigins);
                    await ResponseBuilder.SendError(
                        context.Response,
                        HttpStatusCode.InternalServerError,
                        "Internal server error"
                    );
                }
                catch (Exception writeEx)
                {
                    // If writing the error fails (e.g. headers sent), just log warning and stop.
                    LogApi.Warning($"Could not send error response: {writeEx.GetType().Name}");
                    context.Response.Abort();
                }
            }
            finally
            {
                // Clean up route parameters
                lock (_routeParameters)
                {
                    _routeParameters.Remove(context);
                }
            }
        }

        private async Task HandleNoRouteFound(
            RimApiContext context,
            string method,
            string path
        )
        {
            LogApi.Warning($"No route found for {method} {path}");

            // Log available routes for debugging
            var availableRoutes = _routes
                .Where(r => r.Method == method)
                .Select(r => r.PathPattern)
                .ToHashSet();

            if (availableRoutes.Any())
            {
                LogApi.Info($"Available {method} routes: {string.Join(", ", availableRoutes)}");
            }

            CorsUtil.WriteCors(context.Request, context.Response, _allowedOrigins);
            await ResponseBuilder.SendError(
                context.Response,
                HttpStatusCode.NotFound,
                $"Endpoint not found: {method} {path}"
            );
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return "/";

            // Trim trailing slash except for root path
            if (path.Length > 1 && path.EndsWith("/"))
                path = path.TrimEnd('/');

            return path;
        }

        // Get route parameters from context
        public Dictionary<string, string> GetRouteParameters(RimApiContext context)
        {
            lock (_routeParameters)
            {
                return _routeParameters.TryGetValue(context, out var parameters)
                    ? parameters
                    : new Dictionary<string, string>();
            }
        }

        // Get specific route parameter
        public string GetRouteParameter(RimApiContext context, string paramName)
        {
            var parameters = GetRouteParameters(context);
            return parameters.TryGetValue(paramName, out var value) ? value : null;
        }

        private class Route
        {
            public string Method { get; }
            public Regex Pattern { get; }
            public string PathPattern { get; }
            public Func<RimApiContext, Task> Handler { get; }

            public Route(string method, string path, Func<RimApiContext, Task> handler)
            {
                Method = method;
                PathPattern = path;
                Handler = handler;

                // Convert route pattern to regex with named groups
                // Supports both {param} and :param syntax
                var regexPattern =
                    "^"
                    + Regex
                        .Escape(path)
                        .Replace("\\{", "(?<param_")
                        .Replace("\\}", ">[^/]+)")
                        .Replace("\\:", "(?<param_")
                    + "$";

                Pattern = new Regex(regexPattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
            }
        }

        private class RouteMatch
        {
            public Route Route { get; }
            public Dictionary<string, string> Parameters { get; }

            public RouteMatch(Route route, Dictionary<string, string> parameters)
            {
                Route = route;
                Parameters = parameters;
            }
        }
    }

    // Extension methods for easier route parameter access
    public static class RouterExtensions
    {
        public static Dictionary<string, string> GetRouteParams(
            this RimApiContext context,
            Router router
        )
        {
            return router.GetRouteParameters(context);
        }

        public static string GetRouteParam(
            this RimApiContext context,
            Router router,
            string paramName
        )
        {
            return router.GetRouteParameter(context, paramName);
        }

        public static string GetRouteParam(
            this RimApiContext context,
            Router router,
            string paramName,
            string defaultValue
        )
        {
            return router.GetRouteParameter(context, paramName) ?? defaultValue;
        }

        public static int GetRouteParamInt(
            this RimApiContext context,
            Router router,
            string paramName,
            int defaultValue = 0
        )
        {
            var value = router.GetRouteParameter(context, paramName);
            return int.TryParse(value, out int result) ? result : defaultValue;
        }

        public static bool GetRouteParamBool(
            this RimApiContext context,
            Router router,
            string paramName,
            bool defaultValue = false
        )
        {
            var value = router.GetRouteParameter(context, paramName);
            return bool.TryParse(value, out bool result) ? result : defaultValue;
        }
    }
}
