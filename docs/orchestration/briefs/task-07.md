# T7 (mail settings and Send to Kindle)

Read `docs/orchestration/briefs/common.md` first, then `notes/series.md` and `reports/task-05.md`, `reports/task-06.md`. Worktree `.claude/worktrees/task-07`, branch `task/07-mail`.

## Goal
An admin can set up a mail server. When it is set up, users can send a book to their Kindle or another e-reader by mail. **The user's own rule: Send to Kindle is available only when mail settings are in.**

## Scope
1. **Mail settings** in the admin settings: on/off, host, port, security (STARTTLS, TLS, none), user name, password, sender address and name, size limit for attachments.
   - "Configured" is one server-side property (enabled, host, valid sender, and a password if there is a user name). Everything else asks that property.
   - The password is **write-only**: the API never returns it, only whether one is stored. Leaving it out keeps it, there is a way to remove it, and it never reaches a log or an error message. Changing host, port or security while keeping the stored password must ask for the password again, so it can't be sent to another server.
   - Store it protected with the app's existing Data Protection keys. A password that can't be read any more counts as missing, with a clear message to the admin.
   - `GET /admin/settings` returns `settings.Current` as it is today, so take care that nothing leaks through it, and that saving other settings doesn't wipe the mail ones.
2. **Test mail**: a button that sends one to an address the admin types, with the entered settings or the saved ones, and shows a useful error (can't connect, certificate, sign-in refused, sender refused). Certificates are always checked.
3. **Only when configured**: with mail not configured there is no button on the book page, no menu entry, no Kindle address field in the user's settings, nothing in the bot, and the endpoints refuse. It appears and disappears without restarting the server. `/config` may say that mail is available, and nothing more about it.
4. **User's address**: each user stores their own e-reader address in their settings. Validate it as a single address; no line breaks, lists or display names. Show the sender address to approve in Amazon's settings, with a short explanation, to signed-in users only.
5. **Sending**: from the book page, and from the bot's book card.
   - EPUB goes as it is, FB2 and other formats are converted to EPUB with the existing conversion; PDF and what Amazon accepts today go as they are. Look up Amazon's current list of formats and size limit, and write down the source. Formats that can't be sent don't offer the button.
   - Works for books inside archives, and with edited metadata and covers, like a normal download.
   - File name and subject are safe with Cyrillic and with quotes or line breaks in a title.
   - Too large: say so before sending, with both sizes.
   - Send in the background with a bounded queue and a timeout, so a slow mail server never holds a request. The user sees whether it was handed to the mail server or failed, and why. Say "sent", not "delivered": Amazon may still refuse it.
   - Don't keep whole large books in memory several times over.
6. **Limits**: signed-in users only, for books they can see, to their own address only. Rate limit per user, so nobody turns the server into a mail cannon. No sending for anonymous readers.
7. **For T8**: a small mail service that T8 can use for notices.

MailKit is the suggested library; check the licence and advisories. The Content-Security-Policy from T6 blocks anything from other origins.

## Mockup
New: the mail section in the admin settings, the e-reader field in the user's settings, and the send button with its states on the book page. 1280 and 390 px, light and dark. Ask for approval with AskUserQuestion before building the views, and do the backend meanwhile.

## Tests
Integration with a fake SMTP server inside the test process: sending EPUB and converted FB2 (open the attachment and check it), not configured (nothing offered, endpoints refuse), password never returned or logged and kept on saving, password asked for again after a host change, other users, invisible books, limits, header injection through title and address, server refusing or hanging. vitest for new logic. All existing tests pass.

## Runtime check
Chrome with a local fake SMTP server: set up mail, send the test mail, save an address, send a book, look at the received message; then switch mail off and see everything disappear. **Never send mail to a real address or a real mail server.** Send screenshots of the real views.

Check `free -m`, `df -h /` and `uptime` first. Commit working steps often: the usage limit can stop a session at any time.

## Docs
README: feature line, how to set up mail (an app password, for example) and how to approve the sender at Amazon. Release notes.
