using System.Diagnostics;
using System.Text.RegularExpressions;

namespace HeapCare.Observability.Redaction;

/// <summary>
/// Sanitizes telemetry tags, diagnostic attributes, and message strings so PHI,
/// credentials, tokens, and connection strings never leak into metrics, traces,
/// logs, or health diagnostic payloads.
/// </summary>
public static partial class ObservabilityRedactor
{
    public const string RedactedValue = "[REDACTED]";
    public const int DefaultMaxAttributeValueLength = 256;

    private static readonly HashSet<string> SensitiveTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "dob",
        "phone",
        "mobile",
        "email",
        "aadhaar",
        "aadhar",
        "token",
        "secret",
        "password",
        "passphrase",
        "passwd",
        "pwd",
        "authorization",
        "bearer",
        "credential",
        "credentials",
        "mrn",
        "uhid",
        "abha",
        "otp",
        "cookie",
        "diagnosis"
    };

    private static readonly string[] SensitiveNormalizedSubstrings =
    [
        "patientname",
        "dateofbirth",
        "phonenumber",
        "emailaddress",
        "aadhaar",
        "aadhar",
        "accesstoken",
        "refreshtoken",
        "idtoken",
        "clientsecret",
        "apikey",
        "privatekey",
        "secretkey",
        "encryptionkey",
        "accesskey",
        "sharedaccesskey",
        "connectionstring",
        "setcookie",
        "clinicalnote",
        "patientid"
    ];

    [GeneratedRegex(@"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.CultureInvariant)]
    private static partial Regex AuthSchemeValueRegex();

    [GeneratedRegex(@"(?i)(Password|Pwd|Secret|SharedAccessKey|AccountKey|ApiKey|Token|Passphrase)\s*=\s*[^;\s]+", RegexOptions.CultureInvariant)]
    private static partial Regex ConnectionStringSecretRegex();

    [GeneratedRegex(@"(?i)([a-z][a-z0-9+.\-]*://)[^/\s:@]+:[^@\s]+@", RegexOptions.CultureInvariant)]
    private static partial Regex UriCredentialsRegex();

    /// <summary>
    /// Returns true if an attribute, tag, or log-property key is likely to hold
    /// PHI, PII, credentials, or authorization secrets.
    /// </summary>
    public static bool IsSensitiveKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return true;
        }

        var tokens = TokenizeKey(key);
        foreach (var token in tokens)
        {
            if (SensitiveTokens.Contains(token))
            {
                return true;
            }
        }

        var normalized = string.Concat(tokens);
        foreach (var pattern in SensitiveNormalizedSubstrings)
        {
            if (normalized.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Scrubs inline credentials (Bearer tokens, connection-string passwords,
    /// embedded URI user:password) from free-form text and enforces a length bound.
    /// </summary>
    public static string SanitizeText(string? text, int maxLength = DefaultMaxAttributeValueLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var sanitized = AuthSchemeValueRegex().Replace(text, $"$1 {RedactedValue}");
        sanitized = ConnectionStringSecretRegex().Replace(sanitized, $"$1={RedactedValue}");
        sanitized = UriCredentialsRegex().Replace(sanitized, $"$1{RedactedValue}@");

        if (maxLength > 0 && sanitized.Length > maxLength)
        {
            return sanitized[..maxLength];
        }

        return sanitized;
    }

    /// <summary>
    /// Returns <see cref="RedactedValue"/> when <paramref name="key"/> is sensitive;
    /// otherwise sanitizes string values for inline credentials and length bounds.
    /// </summary>
    public static object? SanitizeValue(string? key, object? value, int maxLength = DefaultMaxAttributeValueLength)
    {
        if (IsSensitiveKey(key))
        {
            return RedactedValue;
        }

        if (value is string str)
        {
            return SanitizeText(str, maxLength);
        }

        return value;
    }

    /// <summary>
    /// Filters an attribute sequence for metric/trace tags by dropping sensitive keys
    /// and scrubbing inline secrets from retained string values.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, object?>> SanitizeTags(
        IEnumerable<KeyValuePair<string, object?>>? attributes,
        int maxValueLength = DefaultMaxAttributeValueLength)
    {
        if (attributes is null)
        {
            return Array.Empty<KeyValuePair<string, object?>>();
        }

        var result = new List<KeyValuePair<string, object?>>();
        foreach (var pair in attributes)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || IsSensitiveKey(pair.Key))
            {
                continue;
            }

            var safeValue = pair.Value is string text
                ? SanitizeText(text, maxValueLength)
                : pair.Value;

            result.Add(new KeyValuePair<string, object?>(pair.Key, safeValue));
        }

        return result;
    }

    /// <summary>
    /// Appends non-sensitive, sanitized attributes into a <see cref="TagList"/>
    /// suitable for <see cref="System.Diagnostics.Metrics"/> instruments.
    /// </summary>
    public static TagList BuildSafeTagList(
        IEnumerable<KeyValuePair<string, object?>>? baseTags,
        IEnumerable<KeyValuePair<string, object?>>? extraTags = null,
        int maxValueLength = DefaultMaxAttributeValueLength)
    {
        var tags = new TagList();

        if (baseTags is not null)
        {
            foreach (var pair in SanitizeTags(baseTags, maxValueLength))
            {
                tags.Add(pair.Key, pair.Value);
            }
        }

        if (extraTags is not null)
        {
            foreach (var pair in SanitizeTags(extraTags, maxValueLength))
            {
                tags.Add(pair.Key, pair.Value);
            }
        }

        return tags;
    }

    /// <summary>
    /// Produces a redacting diagnostic dictionary where sensitive keys retain their
    /// key name with <see cref="RedactedValue"/> and safe keys have inline secrets scrubbed.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> RedactDictionary(
        IEnumerable<KeyValuePair<string, object?>>? data,
        int maxValueLength = DefaultMaxAttributeValueLength)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (data is null)
        {
            return result;
        }

        foreach (var pair in data)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
            {
                continue;
            }

            result[pair.Key] = SanitizeValue(pair.Key, pair.Value, maxValueLength);
        }

        return result;
    }

    private static List<string> TokenizeKey(string key)
    {
        var tokens = new List<string>();
        var current = new List<char>(key.Length);

        for (var i = 0; i < key.Length; i++)
        {
            var ch = key[i];
            if (!char.IsLetterOrDigit(ch))
            {
                if (current.Count > 0)
                {
                    tokens.Add(new string(current.ToArray()));
                    current.Clear();
                }

                continue;
            }

            if (i > 0 && char.IsUpper(ch) && current.Count > 0 && char.IsLower(key[i - 1]))
            {
                tokens.Add(new string(current.ToArray()));
                current.Clear();
            }

            current.Add(char.ToLowerInvariant(ch));
        }

        if (current.Count > 0)
        {
            tokens.Add(new string(current.ToArray()));
        }

        return tokens;
    }
}
