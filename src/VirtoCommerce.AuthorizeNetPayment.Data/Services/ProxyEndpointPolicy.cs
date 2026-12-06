using System;
using System.Collections.Generic;
using System.Linq;

namespace VirtoCommerce.AuthorizeNetPayment.Data.Services
{
    /// <summary>
    /// Matches a proxy endpoint and HTTP client name against the allow-lists from the configuration.
    /// </summary>
    internal static class ProxyEndpointPolicy
    {
        private static readonly string[] _encodedSeparators = ["%2F", "%5C"];

        public static bool IsHttpClientAllowed(string httpClientName, IEnumerable<string> allowedHttpClientNames)
        {
            return !string.IsNullOrEmpty(httpClientName)
                && allowedHttpClientNames?.Contains(httpClientName, StringComparer.Ordinal) == true;
        }

        public static bool IsEndpointAllowed(string endpointUrl, IEnumerable<string> allowedEndpoints)
        {
            if (allowedEndpoints == null ||
                !Uri.TryCreate(endpointUrl, UriKind.Absolute, out var endpoint) ||
                !IsPlainEndpoint(endpoint))
            {
                return false;
            }

            return allowedEndpoints.Any(x => IsEndpointMatch(endpoint, x));
        }

        private static bool IsPlainEndpoint(Uri endpoint)
        {
            var hasExtraParts = !string.IsNullOrEmpty(endpoint.UserInfo)
                || !string.IsNullOrEmpty(endpoint.Query)
                || !string.IsNullOrEmpty(endpoint.Fragment);

            return !hasExtraParts
                && !_encodedSeparators.Any(x => endpoint.AbsolutePath.Contains(x, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsEndpointMatch(Uri endpoint, string allowedEndpoint)
        {
            if (!Uri.TryCreate(allowedEndpoint, UriKind.Absolute, out var allowed) ||
                Uri.Compare(endpoint, allowed, UriComponents.SchemeAndServer | UriComponents.StrongPort, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) != 0)
            {
                return false;
            }

            // Only an entry written with a trailing "/" allows the paths below it; any other entry is an exact match.
            var allowedPath = allowed.AbsolutePath;

            return allowedEndpoint.TrimEnd().EndsWith('/')
                ? endpoint.AbsolutePath.StartsWith(allowedPath, StringComparison.Ordinal)
                : string.Equals(endpoint.AbsolutePath.TrimEnd('/'), allowedPath.TrimEnd('/'), StringComparison.Ordinal);
        }
    }
}
