# Security policy

## Reporting a vulnerability

Please report vulnerabilities privately through GitHub:
**Security → Report a vulnerability** on the repository page
([private vulnerability reporting](https://docs.github.com/en/code-security/security-advisories/guidance-on-reporting-and-writing-information-about-vulnerabilities/privately-reporting-a-security-vulnerability)).

Do not open a public issue for security problems. You will get an answer within a few days.

## Scope

Burl opens Git repositories that may come from untrusted sources. Of particular interest are:

- any way to make Burl run a command defined by an opened repository without the user's consent,
- any way to make Burl modify a repository (v1 is read-only apart from saving a file edited in the diff viewer),
- access to the local API from another process or website without the session token.

## Supported versions

Only the latest release receives security fixes. Installed copies update automatically.
