# Security

Please report a vulnerability privately, through
[Report a vulnerability](https://github.com/NemesLaszlo/BigQueryWrapper/security/advisories/new) on the Security tab,
not in a public issue. Leave real keys and data out of the report.

Fixes go into the latest version.

What the library does to protect credentials: `ConnectionString` leaves the credential out, error messages never quote
it, and connection strings load only service account and authorized-user credentials. See
[Connecting](docs/connection.md) for how to work without a stored key.
