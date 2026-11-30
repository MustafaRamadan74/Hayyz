# Stage 07 · Sign-in and API authorization

Mustafa authorized stage 07. The browser signs in at /sign-in and communicates with the API through the same website origin. ASP.NET Core Identity verifies passwords. PostgreSQL stores only the digest of each opaque session token. The cookie is HttpOnly and SameSite Strict. The API checks the current account state, security stamp and expiry on every authenticated request and requires antiforgery tokens for writes, including sign-in. Identity locks an account temporarily after five consecutive failed passwords. The login route also has a request limit.

The API provides sign-in, sign-out, the current user, password change, account creation and activation, password reset, role membership and scoped grant administration. The seven resource policies use current layer and scope grants and role limits. Existing sessions observe scope and role changes as they happen. Account-wide administration requires management coverage across the configured layer/scope pairs. Role or grant administration cannot be used to revoke one's own administrative ability.

## API acceptance

The isolated API ran with the restricted PostgreSQL login. All eight accounts signed in through the API. A matrix of 96 feature checks covered both scopes and six per-feature actions. Separate checks exercised PublishLayer in allowed and denied scopes. The clerk could pass the document upload permission check and was denied the geometry edit action. File upload itself belongs to stage 09.

Other acceptance cases passed for incorrect credentials, absent CSRF, lockout, logout with cookie replay, expired server session, disabled and re-enabled accounts, immediate grant revocation, password change and reset, and role change without a new login. Account audit events exclude credentials and session tokens.

Playwright signed in through the Next.js proxy, confirmed the HttpOnly SameSite cookie and an authenticated page reload, then signed out and received HTTP 401 from the protected profile route. The five existing database regression tests passed. The stage 06 fixture test has its own verification script.

For local review, open http://127.0.0.1:3000/sign-in and use an account from the private credential file created in stage 06. Administrative account and grant operations are available through the API. The admin workspace is scheduled later in the playbook.

The local stack was rebuilt and migrated. The sign-in page and CSRF endpoint returned HTTP 200, while the anonymous profile returned HTTP 401. All three local map, Swagger and PDF regressions passed after waiting for HTTP readiness. Stage 07 is ready for owner review.
