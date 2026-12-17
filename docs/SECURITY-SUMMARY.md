# CareConnect security summary (for buyer review)

Abhi Ram Software Solutions Private Limited. Draft for the buyer's security questionnaire. Have counsel review before sending.

## Deployment model
- Runs on the customer's own server or cloud account. ARSS hosts no customer data and does not receive PHI.
- ARSS support is remote and only with access the customer grants and can revoke.

## Controls present in the product
- Sign-in with role-based access; JWT bearer for the API.
- PHI masked in logs, screens and failure alerts (alerts carry counts only).
- Audit trail of sign-ins, configuration changes and mapping saves.
- Duplicate-message guard, retry and dead-letter handling, per-record error isolation for database loads.
- TLS option for MLLP; destination and folder checks block internal/metadata addresses (SSRF guard).
- Stored connection secrets are encrypted with ASP.NET Data Protection.
- Health endpoints return only Healthy/Unhealthy.

## Not yet in place (be honest with buyers)
- No third-party penetration test or SOC 2 / HITRUST report.
- Not load-tested at hospital volume; single-node active/passive only (see HIGH-AVAILABILITY.md).
- Automated tests exist but have not yet been run in CI.

## BAA position
ARSS does not host or access PHI in the standard on-premises model, so a BAA is needed only if support staff can see PHI. If so, sign the BAA template in BAA-TEMPLATE.md.
