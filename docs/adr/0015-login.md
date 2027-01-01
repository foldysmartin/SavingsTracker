# 0015 — Login

## Status

Accepted

Adds two exceptions to [0010](0010-giraffe-web-app.md): signing in and signing out answer with a
redirect, and the app keeps a login cookie.

## Context

Every page and form was open to anyone who could reach the port. The app has one user, runs locally
over plain HTTP, and shows financial data. It needs a login, but no accounts, roles or registration.
The login should also be easy to remove.

## Decision

One user signs in with a username, a password and a six-digit code from an authenticator app. The user
of an account is a label and not a login, so whoever is signed in sees the accounts of every user.

- `Authentication.Credentials` checks the username and password, and
  `Authentication.AuthenticatorCode` checks the code. The web project owns HTTP, the cookie, files and
  logging. Its login code lives in `Api/Login.fs` and `Views/Login.fs`; `Program.fs` only calls into
  them.
- The credentials come from `Authentication:Username` and `Authentication:PasswordHash`. The app
  stores no password, only a `PasswordHasher` hash. The secret behind the codes comes from
  `Authentication:AuthenticatorSecret`. Only in `Development` may it be missing: sign-in then needs no
  code, the form has no field for it, and a warning is logged at startup. `main` checks the settings
  before it opens the database. When one is missing or malformed, it names the setting on standard
  error, never its value, and exits with code 1.
- The code is checked only after the username and password are accepted, so a mistyped password does not
  use up a code. A wrong code still counts as an attempt.
- Each code works once. The time step of the last accepted code is stored in `last-used-step` beside the
  database, so a used code stays used after a restart. When the file is damaged, or cannot be read or
  written, the sign-in is refused with status 500 and the reason is logged as an error.
- `requireSignIn` wraps every route except `/login`, so a new route is protected by default. A
  signed-out request is redirected to `/login`, and a signed-out POST is not processed. Static files
  are served before the check and stay public.
- The redirect carries the address to return to in `returnUrl`: the requested address with its query,
  or, for a POST, the page that shows the posted form. The login form keeps it in a hidden field.
- `returnUrl` can be edited, so it is checked when the page is shown and again when the form is
  posted. It must start with a single `/`, contain only printable ASCII and no backslash, and not
  point to `/login` or `/logout`. Any other value becomes `/`.
- `POST /login` validates the antiforgery token like every other form. A correct sign-in redirects to
  the return address. A wrong one renders the form again with status 400 and one message that does not say which field
  was wrong.
- A submitted username gets five attempts a minute; further ones get status 429. The count is kept in
  memory.
- The login is an ASP.NET Core cookie, `SavingsTracker.Auth`. It lasts 14 days, renewed by visits, and
  is `HttpOnly` and `SameSite=Lax`. Its `Secure` flag follows the request, because the app is served
  over plain HTTP. The server keeps no list of logins.
- The cookie carries a fingerprint: a SHA-256 hash of the sorted keys and values directly under
  `Authentication`. A cookie whose fingerprint differs from the current one is rejected. The hash names
  no setting, so a setting can be added or removed without changing it.
- "Sign out" in the navigation opens `/logout`, which asks for confirmation. `POST /logout` validates
  the antiforgery token, clears the cookie and redirects to `/login`.
- The keys that protect the cookie are stored in `keys/` beside the database, under a fixed
  application name.
- Refused sign-ins are logged as warnings with the error and the remote address. The submitted
  username, password and code are never logged.

## Consequences

- The app does not start until credentials are configured, also in development. `README.md` describes
  how to create them.
- An ordinary restart does not sign anyone out, but it does reset the attempt counts.
- Changing anything under `Authentication` signs out every device after a restart.
- What was typed into a form is lost when the login has ended before it is posted.
- Signing out clears the cookie in that browser only. A copied cookie works until it expires or a
  setting changes.
- Losing the phone means configuring a new secret and restarting, which signs out every device. There
  are no recovery codes.
- Signing in again right after signing out needs the next code.
- A damaged `last-used-step` closes the sign-in until the file is deleted. Turning the clock back does
  the same until time passes the last used step. Existing logins keep working.
- The keys are not encrypted on disk. Anyone who can read the folder can forge a login.
- Attempts are limited per username, so anyone who can reach the app and knows the username can block
  sign-in for a minute at a time. Existing logins keep working.
- The web tests sign in through the real form. Their login cookie reads the system clock, so a scenario
  that breaks the app's clock still reaches the page it tests.
- Removing the login means deleting the two libraries, the two web files and their tests, the calls in
  `Program.fs`, and the "Sign out" link in `Views/Layout.fs`. The codes can also be removed alone.
