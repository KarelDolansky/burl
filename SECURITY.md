# Security policy

## Reporting a vulnerability

Please report vulnerabilities privately through GitHub:
**Security → Report a vulnerability** on the repository page
([private vulnerability reporting](https://docs.github.com/en/code-security/security-advisories/guidance-on-reporting-and-writing-information-about-vulnerabilities/privately-reporting-a-security-vulnerability)).

Do not open a public issue for security problems. You will get an answer within a few days.

## Scope

Burl opens Git repositories that may come from untrusted sources. Of particular interest are:

- any way to make Burl run a command defined by an opened repository without the user's consent,
- any way to make Burl change a repository without an explicit action of the user, or change more than that action says,
- access to the local API from another process or website without the session token.

## Supported versions

Only the latest release receives security fixes. Installed copies update automatically.
