namespace Nunam.API.Auth
{
    public static class RequestGuards
    {
        /// <summary>Sent by the web UI on every state-changing request.</summary>
        public const string CsrfHeader = "X-Nunam-Request";

        /// <summary>
        /// Rejects state-changing <c>/api</c> requests without <see cref="CsrfHeader"/>. A page on another
        /// site can only add a custom header after a CORS preflight, which this API never answers for a cookie path, so
        /// this holds even where <c>SameSite</c> cookies don't (older browsers, sibling subdomains).
        /// Exempt: <c>/api/agent</c> and <c>/api/mcp</c>, which sign in from a bearer token only, which a browser never
        /// sends on its own, and OAuth's token, registration and revocation endpoints, which take no session at all.
        /// </summary>
        public static IApplicationBuilder UseCsrfHeaderCheck(this IApplicationBuilder app) => app.Use(async (http, next) =>
        {
            var method = http.Request.Method;
            var safe = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
            if (!safe && http.Request.Path.StartsWithSegments("/api") && !http.Request.Path.StartsWithSegments("/api/agent") && !TokenOnly(http.Request.Path)
                && http.Request.Headers[CsrfHeader] != "1")
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                await http.Response.WriteAsJsonAsync(new { title = $"Missing the {CsrfHeader} header." });
                return;
            }

            await next();
        });

        /// <summary>Paths that never read the session cookie: bearer-token MCP, OAuth's own endpoints, and discovery.</summary>
        private static bool TokenOnly(PathString path) =>
            path.StartsWithSegments("/api/mcp") || path.StartsWithSegments("/api/oauth/token")
            || path.StartsWithSegments("/api/oauth/register") || path.StartsWithSegments("/api/oauth/revoke")
            || path.StartsWithSegments("/.well-known");

        /// <summary>
        /// Lets browser-based MCP clients (the MCP Inspector, web chat apps) reach the paths that take no cookie.
        /// No credentials are allowed, so a page on another site gains nothing it couldn't do from its own server.
        /// Cookie paths stay without CORS, which <see cref="UseCsrfHeaderCheck"/> relies on.
        /// </summary>
        public static IApplicationBuilder UseTokenOnlyCors(this IApplicationBuilder app) => app.Use(async (http, next) =>
        {
            if (TokenOnly(http.Request.Path) && http.Request.Headers.Origin.Count > 0)
            {
                var headers = http.Response.Headers;
                headers.AccessControlAllowOrigin = "*";
                headers.AccessControlExposeHeaders = "WWW-Authenticate, Mcp-Session-Id, Mcp-Protocol-Version";
                if (HttpMethods.IsOptions(http.Request.Method))
                {
                    headers.AccessControlAllowMethods = "GET, POST, DELETE, OPTIONS";
                    headers.AccessControlAllowHeaders = "Authorization, Content-Type, Accept, Mcp-Session-Id, Mcp-Protocol-Version, Last-Event-ID";
                    headers.AccessControlMaxAge = "600";
                    http.Response.StatusCode = StatusCodes.Status204NoContent;
                    return;
                }
            }
            await next();
        });

        /// <summary>Nothing the API serves needs to run, load or be framed; only PDFs opened inline relax the framing.</summary>
        public static IApplicationBuilder UseApiSecurityHeaders(this IApplicationBuilder app) => app.Use((http, next) =>
        {
            var headers = http.Response.Headers;
            headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            if (http.Request.Path.StartsWithSegments("/api/auth")) headers.CacheControl = "no-store";
            return next();
        });
    }
}
