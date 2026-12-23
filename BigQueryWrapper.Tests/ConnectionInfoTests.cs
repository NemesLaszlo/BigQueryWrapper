using System.Security.Cryptography;
using System.Text.Json;

namespace BigQueryWrapper.Tests;

public class ConnectionInfoTests
{
    private const string Emulator = "ProjectId=p;Location=EU;Endpoint=http://localhost:9050;";

    [Test]
    public void Reads_every_key()
    {
        var info = BQConnectionInfo.FromConnectionString(
            "ProjectId=p;Location=EU;Timeout=30;DefaultDatasetProjectId=dp;DefaultDatasetId=d;Endpoint=http://localhost:9050")!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(info.ProjectId, Is.EqualTo("p"));
            Assert.That(info.Location, Is.EqualTo("EU"));
            Assert.That(info.DefaultTimeout, Is.EqualTo(30));
            Assert.That(info.DefaultDatasetProjectId, Is.EqualTo("dp"));
            Assert.That(info.DefaultDatasetId, Is.EqualTo("d"));
            Assert.That(info.Endpoint, Is.EqualTo("http://localhost:9050"));
        }
    }

    [Test]
    public void Accepts_any_case_spaces_and_the_spaced_key_names()
    {
        var info = BQConnectionInfo.FromConnectionString(
            " project id = p ; LOCATION = EU ; Default Dataset Id = d ; Default Dataset Project Id = dp ; endpoint = http://localhost:9050 ")!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(info.ProjectId, Is.EqualTo("p"));
            Assert.That(info.Location, Is.EqualTo("EU"));
            Assert.That(info.DefaultDatasetId, Is.EqualTo("d"));
            Assert.That(info.DefaultDatasetProjectId, Is.EqualTo("dp"));
        }
    }

    [TestCase("Timeout=;", 120)]
    [TestCase("Timeout=abc;", 120)]
    [TestCase("Timeout=-5;", 120)]
    [TestCase("Timeout=0;", 0)]
    [TestCase("", 120)]
    public void Falls_back_to_the_default_timeout(string part, int expected) =>
        Assert.That(BQConnectionInfo.FromConnectionString(Emulator + part)!.DefaultTimeout, Is.EqualTo(expected));

    [Test]
    public void Reads_a_service_account_key_wherever_it_stands([Values] bool isLast, [Values] bool isIndented)
    {
        var json = CreateServiceAccountKey(isIndented);
        var text = isLast ? $"ProjectId=p;Location=EU;CredentialJson={json}" : $"CredentialJson={json};ProjectId=p;Location=EU";

        var info = BQConnectionInfo.FromConnectionString(text)!;

        Assert.That(info.ProjectId, Is.EqualTo("p"));
        Assert.That(info.Credential, Is.Not.Null);
    }

    [Test]
    public void Reads_a_quoted_service_account_key()
    {
        var builder = new System.Data.Common.DbConnectionStringBuilder
        {
            ["ProjectId"] = "p",
            ["Location"] = "EU",
            ["CredentialJson"] = CreateServiceAccountKey(false)
        };

        Assert.That(BQConnectionInfo.FromConnectionString(builder.ConnectionString)!.Credential, Is.Not.Null);
    }

    [Test]
    public void Reads_a_key_with_separators_and_braces_inside_its_strings()
    {
        var json = CreateServiceAccountKey(false, clientId: "a;b}c={\\\"");

        Assert.That(BQConnectionInfo.FromConnectionString($"CredentialJson={json};ProjectId=p;Location=EU")!.Credential, Is.Not.Null);
    }

    [TestCase("Location=EU;", "'ProjectId'")]
    [TestCase("ProjectId=p;", "'Location'")]
    [TestCase("ProjectId=p;Location=EU;", "Required property 'CredentialJson' is missing from ConnectionString or not a valid JSON. It must begin with '{' and end with '}'")]
    [TestCase("ProjectId=p;Location=EU;CredentialJson=secret;", "'CredentialJson' is missing")]
    [TestCase("ProjectId=p;Location=EU;CredentialJson={\"type\":\"external_account\"};", "Required property 'CredentialJson' cannot be converted to Google Credentials. Please check the validity of the JSON.")]
    [TestCase("ProjectId=p;Location=EU;Endpoint=file:///etc/passwd;", "'Endpoint'")]
    public void Explains_what_is_wrong(string text, string expected) =>
        Assert.That(() => BQConnectionInfo.FromConnectionString(text), Throws.ArgumentException.With.Message.Contains(expected));

    [Test]
    public void Does_not_put_the_key_into_the_error()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            BQConnectionInfo.FromConnectionString("ProjectId=p;Location=EU;CredentialJson={\"type\":\"service_account\",\"private_key\":\"hunter2\"};"));

        Assert.That(error!.ToString(), Does.Not.Contain("hunter2"));
    }

    [TestCase("CredentialJson={anything};")]
    [TestCase("CredentialJson=anything;")]
    [TestCase("CredentialJson={\"type\":\"nonsense\"};")]
    [TestCase("")]
    public void Accepts_any_credential_for_an_emulator(string part) =>
        Assert.That(BQConnectionInfo.FromConnectionString(Emulator + part), Is.Not.Null);

    [Test]
    public void Writes_a_connection_string_that_reads_back_the_same()
    {
        var info = new BQConnectionInfo("p", "EU", null, 45, "dp", "with;separator", "http://localhost:9050");

        var copy = BQConnectionInfo.FromConnectionString(info.ToConnectionString())!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(copy.DefaultTimeout, Is.EqualTo(45));
            Assert.That(copy.DefaultDatasetProjectId, Is.EqualTo("dp"));
            Assert.That(copy.DefaultDatasetId, Is.EqualTo("with;separator"));
            Assert.That(copy.Endpoint, Is.EqualTo(info.Endpoint));
        }
    }

    [Test]
    public void Leaves_the_credential_out_of_the_connection_string()
    {
        using var connection = new BQConnection($"ProjectId=p;Location=EU;CredentialJson={CreateServiceAccountKey(false)};");

        Assert.That(connection.ConnectionString, Is.EqualTo("ProjectId=p;Location=EU;Timeout=120;"));
    }

    [Test]
    public void Rejects_a_negative_timeout() =>
        Assert.That(() => new BQConnectionInfo("p", "EU", defaultTimeout: -1), Throws.InstanceOf<ArgumentOutOfRangeException>());

    /// <summary>A key made for this run only.</summary>
    private static string CreateServiceAccountKey(bool isIndented, string clientId = "1")
    {
        using var rsa = RSA.Create(2048);
        var key = new Dictionary<string, string>
        {
            ["type"] = "service_account",
            ["project_id"] = "p",
            ["private_key_id"] = "1",
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(),
            ["client_email"] = "test@example.invalid",
            ["client_id"] = clientId,
            ["token_uri"] = "https://example.invalid/token"
        };
        return JsonSerializer.Serialize(key, new JsonSerializerOptions { WriteIndented = isIndented });
    }
}
