# Security Policy

## Supported Versions

We are actively trying to provide security updates for newer versions of the project.

## Reporting a Vulnerability

We take the security of Beskar.Cache seriously. If you discover a potential security vulnerability, please do not disclose it publicly via GitHub issues. Instead, follow this process:

1. **Private Report:** Submit a private vulnerability report via [GitHub Security Advisories](https://github.com/Beskar-Libraries/Beskar.Cache/security/advisories/new).
2. **Details to Include:**
    * A description of the issue.
    * Potential impact.
    * Steps to reproduce or a Proof of Concept (PoC).
3. **Response Time:** You can expect an acknowledgment of your report within 48-72 hours.

## Our Approach to Security Changes

As with all contributions to this project:
* The maintainer reserves the **exclusive right** to determine if a reported issue constitutes a security vulnerability.
* We reserve the right to accept, reject, or modify any proposed security patches or PRs.
* Any security-related PRs submitted without prior private discussion may be closed to prevent public disclosure of the exploit.

## Best Practices for Users

When using **Beskar.Cache** in your C# projects, we recommend:
* Enabling TLS (`TcpTransportOptions.UseSsl = true`) and authentication tokens (`AuthToken`) whenever exposing `CacheServer` across untrusted networks.
* Configuring explicit memory bounds (`MaxMemoryBytes`, `MaxEntries`), `MaxConnections`, `MaxInFlightScratchBytes`, and `HandshakeTimeout`.
* Loading authentication secrets from a dedicated secret vault or KMS rather than hardcoding them in source code.

## Code Integrity

To maintain the security of the codebase, please ensure all contributions follow `CodeStyle.md`:
* **Indentation:** 3 spaces.
* **Language:** C# (English comments).

---
*Thank you for helping keep Beskar.Cache secure.*
