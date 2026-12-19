# Security policy

Please report vulnerabilities privately through GitHub: **Security > Report a vulnerability** on this repository.
Do not open a public issue for a security problem. Expect an answer within a few days.

Design rules the project keeps: API keys are stored with Windows DPAPI and never logged (see `docs/DIAGNOSTICS.md` and
`src/VAANI.Security`); the local self brain listens on loopback only; actions that change the system ask for permission.
