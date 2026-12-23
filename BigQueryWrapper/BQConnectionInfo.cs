using System.Globalization;
using Google.Apis.Auth.OAuth2;

namespace BigQueryWrapper;

/// <summary>Everything a <see cref="BQConnection"/> needs to reach BigQuery: project, location, credential and defaults.</summary>
public class BQConnectionInfo
{
    /// <summary>The number of seconds a command may run when nothing else is configured.</summary>
    public const int DefaultTimeoutSeconds = 120;

    private int _defaultTimeout;

    /// <summary>Creates the connection settings.</summary>
    /// <param name="projectId">The Google Cloud project that runs, and is billed for, the queries.</param>
    /// <param name="location">The BigQuery location of the data, for example <c>EU</c>, <c>US</c> or <c>europe-west4</c>.</param>
    /// <param name="credential">
    /// The credential to use. When it is <see langword="null"/>, the client uses Application Default Credentials, or a
    /// placeholder token if <paramref name="endpoint"/> is set.
    /// </param>
    /// <param name="defaultTimeout">Seconds a command may run before it is cancelled; 0 means no limit.</param>
    /// <param name="defaultDatasetProjectId">Project of the default dataset; <paramref name="projectId"/> when omitted.</param>
    /// <param name="defaultDatasetId">Dataset used for table names that are not qualified with one.</param>
    /// <param name="endpoint">Base URL of a BigQuery-compatible service such as an emulator.</param>
    /// <exception cref="ArgumentException">A required value is missing, or <paramref name="endpoint"/> is not an http(s) URL.</exception>
    public BQConnectionInfo(string projectId, string location, GoogleCredential? credential = null,
        int defaultTimeout = DefaultTimeoutSeconds, string? defaultDatasetProjectId = null, string? defaultDatasetId = null,
        string? endpoint = null)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(projectId))
            errors.Add("'ProjectId' is a required field for BQConnectionInfo.");
        if (string.IsNullOrWhiteSpace(location))
            errors.Add("'Location' is a required field for BQConnectionInfo.");
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(" ", errors));

        ProjectId = projectId;
        Location = location;
        Credential = credential;
        DefaultTimeout = defaultTimeout;
        DefaultDatasetProjectId = defaultDatasetProjectId;
        DefaultDatasetId = defaultDatasetId;
        Endpoint = ValidateEndpoint(endpoint);
    }

    /// <summary>The Google Cloud project that runs, and is billed for, the queries.</summary>
    public string ProjectId { get; }

    /// <summary>The BigQuery location the jobs run in.</summary>
    public string Location { get; }

    /// <summary>The credential, or <see langword="null"/> for Application Default Credentials.</summary>
    public GoogleCredential? Credential { get; set; }

    /// <summary>Seconds a command may run before it is cancelled; 0 means no limit.</summary>
    public int DefaultTimeout
    {
        get => _defaultTimeout;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _defaultTimeout = value;
        }
    }

    /// <summary>Project of the default dataset. <see cref="ProjectId"/> is used when this is empty.</summary>
    public string? DefaultDatasetProjectId { get; set; }

    /// <summary>Dataset used for table names that are not qualified with one.</summary>
    public string? DefaultDatasetId { get; set; }

    /// <summary>
    /// Optional base URL of a BigQuery-compatible service (an emulator such as goccy/bigquery-emulator). When set, the
    /// client talks to this address instead of bigquery.googleapis.com and a credential is optional: without one a
    /// placeholder access token is sent, which emulators accept.
    /// </summary>
    public string? Endpoint { get; }

    /// <summary>
    /// Writes the settings as a connection string <b>without the credential</b>, so it is safe to log or display. Add a
    /// <c>CredentialJson</c> value before passing it to <see cref="FromConnectionString"/>, unless it has an <c>Endpoint</c>.
    /// </summary>
    public string ToConnectionString()
    {
        var pairs = new (string Key, string? Value)[]
        {
            ("ProjectId", ProjectId),
            ("Location", Location),
            ("Timeout", DefaultTimeout.ToString(CultureInfo.InvariantCulture)),
            ("DefaultDatasetProjectId", DefaultDatasetProjectId),
            ("DefaultDatasetId", DefaultDatasetId),
            ("Endpoint", Endpoint)
        };
        return string.Concat(pairs
            .Where(p => !string.IsNullOrEmpty(p.Value))
            .Select(p => $"{p.Key}={ConnectionStringParser.Quote(p.Value!)};"));
    }

    /// <summary>
    /// Reads a connection string. Keys are case-insensitive: <c>ProjectId</c>, <c>Location</c> and <c>CredentialJson</c>
    /// are required (<c>CredentialJson</c> not when <c>Endpoint</c> is set); <c>Timeout</c>, <c>DefaultDatasetProjectId</c>,
    /// <c>DefaultDatasetId</c> and <c>Endpoint</c> are optional. Unknown keys are ignored.
    /// </summary>
    /// <returns>The settings, or <see langword="null"/> when <paramref name="connectionString"/> is empty.</returns>
    /// <exception cref="ArgumentException">A required value is missing or invalid.</exception>
    public static BQConnectionInfo? FromConnectionString(string? connectionString)
    {
        if (string.IsNullOrEmpty(connectionString))
            return null;

        var values = ConnectionStringParser.Parse(connectionString);

        string? Optional(params string[] names) =>
            names.Select(n => values.GetValueOrDefault(n)).FirstOrDefault(v => !string.IsNullOrEmpty(v));

        string Required(params string[] names) => Optional(names)
            ?? throw new ArgumentException($"Required property '{names[0]}' is missing from ConnectionString");

        var projectId = Required("ProjectId", "Project Id");
        var location = Required("Location");
        var endpoint = Optional("Endpoint");

        // A timeout that is not a number falls back to the default: connection strings stored by earlier versions rely on it.
        var timeout = int.TryParse(Optional("Timeout"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) && t >= 0
            ? t
            : DefaultTimeoutSeconds;

        return new BQConnectionInfo(projectId, location, ReadCredential(Optional("CredentialJson", "Credential Json"), endpoint),
            timeout, Optional("DefaultDatasetProjectId", "Default Dataset Project Id"),
            Optional("DefaultDatasetId", "Default Dataset Id"), endpoint);
    }

    /// <summary>A copy of these settings with another default dataset.</summary>
    internal BQConnectionInfo WithDefaultDataset(string datasetId) =>
        new(ProjectId, Location, Credential, DefaultTimeout, DefaultDatasetProjectId, datasetId, Endpoint);

    private static string? ValidateEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
            return null;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("'Endpoint' must be an absolute http or https URL.", nameof(endpoint));
        return endpoint;
    }

    private static GoogleCredential? ReadCredential(string? json, string? endpoint)
    {
        var isEmulator = !string.IsNullOrWhiteSpace(endpoint);
        if (json is null || !json.StartsWith('{') || !json.EndsWith('}'))
        {
            // An emulator does not validate credentials, so anything in the field, or nothing, is accepted.
            return isEmulator
                ? null
                : throw new ArgumentException("Required property 'CredentialJson' is missing from ConnectionString or not a valid JSON. It must begin with '{' and end with '}'");
        }

        try
        {
            return CreateGoogleCredential(json);
        }
        catch (Exception) when (isEmulator)
        {
            return null;
        }
        catch (Exception e)
        {
            // The original exception is not attached: it can quote the key. Its type is enough to tell the causes apart.
            var reason = e is NotSupportedException ? $" {e.Message}" : $" ({e.GetType().Name})";
            throw new ArgumentException($"Required property 'CredentialJson' cannot be converted to Google Credentials. Please check the validity of the JSON.{reason}");
        }
    }

    /// <summary>
    /// Builds the credential from the key JSON. GoogleCredential.FromJson is obsolete because it loads whatever credential
    /// type the JSON declares (external-account credentials can run local executables); the factory loads only the types
    /// a BigQuery connection is configured with: a service account key, or an authorized-user file.
    /// </summary>
    private static GoogleCredential CreateGoogleCredential(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var type = doc.RootElement.TryGetProperty("type", out var typeProperty) ? typeProperty.GetString() : null;
        return type switch
        {
            JsonCredentialParameters.ServiceAccountCredentialType =>
                CredentialFactory.FromJson<ServiceAccountCredential>(json).ToGoogleCredential(),
            JsonCredentialParameters.AuthorizedUserCredentialType =>
                CredentialFactory.FromJson<UserCredential>(json).ToGoogleCredential(),
            _ => throw new NotSupportedException("Only the 'service_account' and 'authorized_user' credential types are supported.")
        };
    }
}
