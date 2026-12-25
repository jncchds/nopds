# T7 report: mail settings and Send to Kindle

Branch `task/07-mail`, on top of `improvements`. One migration: `EReaderAddress` (a column of the users). New package:
MailKit 5.2.0 (MIT, managed code only). Widened by the user during the task: a Google account as an alternative to SMTP.

## Built

- **Mail settings** (Administration → Settings → Mail): SMTP or Google account, sender, attachment limit, test mail with the
  server's answer. Kept in a settings row of their own, so `/admin/settings` neither shows nor overwrites them.
- **`MailSettings.Configured`** is the one property everything asks. While it is false: no button, no address field, nothing in
  the bot, the users' endpoints answer 404. No restart needed.
- **SMTP**: password encrypted with Data Protection, never returned or logged, kept when left out, removable, and asked for
  again when server, port or security change. Certificates always checked (revocation lists are not).
- **Google**: Gmail API with the scope `gmail.send`. Sending through Google's SMTP would need `https://mail.google.com/`, full
  access to the mailbox. Client secret and refresh token follow the rules of the password. Admins only, one-time state bound
  to the admin and to a cookie of the browser that started, PKCE, redirect address made from the configured address and not
  from the Host header, full-page redirect, unchanged Content-Security-Policy. Disconnecting, another account or another
  client also revokes the token at Google. `invalid_grant` turns mail off, and the settings say why.
- **Users**: own e-reader address, and the sender to approve at Amazon (for Google: the connected account's address).
- **Sending** from the book page and the bot's card: EPUB, PDF, TXT, RTF, HTML as is, the rest as EPUB. Queue of 100, two
  workers, 20 books per user and hour, limits for sign-in, stalls and the whole mail. Access is checked again before sending.
- **Endpoints**: `GET/PUT /admin/mail`, `POST /admin/mail/test`, `POST/DELETE /admin/mail/google`,
  `GET /admin/mail/google/callback`, `GET/PUT /me/ereader`, `GET/POST /books/{id}/send` (all under `/api/v1`).
- **For T8**: `Mailer.Available` and `Mailer.SendAsync(OutgoingMail)` in `Nopds.Mail`, the same for both ways.

## Facts looked up (2026-12-25)

- Amazon: 50 MB per mail; EPUB, PDF, TXT, RTF, HTML and images; no Word files on its list.
- Gmail: 25 MB per mail for personal accounts, about 18 MB of book after encoding; the API itself takes 35 MB. The limit shown
  to users is the smaller of the admin's and Google's.
- Google ends connections after 7 days while the consent screen is in "Testing", after six months without use, and when the
  password changes. In the README.

## Tests

- Server: 23 cases in `MailTests` and `GoogleMailTests`, with a fake SMTP server and fake Google endpoints in the process.
- Web: 12 vitest tests for the form and the button's states; type check, lint, `lint:i18n` in 4 languages.
- The whole suite runs on GitHub for this branch.

## Checked at runtime (Chrome, scratch PostgreSQL, fake SMTP server, fake Google)

- Nothing shown without mail; wrong password, test, save; address refused and saved; FB2 sent as EPUB, EPUB as is; refusal by
  the server and retry; Google refused, connected, tested, ended by Google while a book was waiting, connected again, disconnected.
- 1280 and 390 px, light and dark, four languages: nothing wider than the page.
- Found there and fixed: the book page stayed on "Sending…" when mail went away meanwhile; the mail worker logged a crash at
  every stop of the app.

## Not checked

- **Real Google, Gmail and Amazon.** No real credentials were used. To try: follow the README section "Mail and Send to
  Kindle", connect the account, send a test mail to yourself, then approve the sender at Amazon and send a book.
- A real Telegram bot (the tests use a fake one), Safari, Firefox, real phones, screen readers.
- The Docker image was not built; the new project is in the Dockerfile's list.

## Decisions

- Users see only the reason of a failure; admins also the server's text, unless it contains a secret.
- States of sent books are kept in memory for a day. Books waiting during a restart are not sent; the page says so.
- Attachment names are transliterated to ASCII; subjects keep Cyrillic.
- Pressing "Connect" saves the settings first. Switching from a working SMTP server to Google therefore stops sending until the
  account is connected.
