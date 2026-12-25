namespace Nopds.Mail;

public enum MailSecurity
{
    StartTls = 0,

    /// <summary>TLS from the first byte (usually port 465).</summary>
    Tls = 1,

    /// <summary>No encryption, also for the password.</summary>
    None = 2,
}

public enum MailProvider
{
    Smtp = 0,

    /// <summary>A Google account, connected with OAuth.</summary>
    Google = 1,
}

/// <summary>
/// What is stored for the mail server, in its own row of the settings table: the other settings are sent to the admin page
/// and saved back as a whole, and must neither show nor lose this.
/// </summary>
internal sealed record StoredMailSettings
{
    public bool Enabled { get; init; }
    public string Host { get; init; } = "";
    public int Port { get; init; } = 587;
    public MailSecurity Security { get; init; }
    public string UserName { get; init; } = "";

    /// <summary>The password, encrypted with the app's Data Protection keys.</summary>
    public string? ProtectedPassword { get; init; }

    public string SenderAddress { get; init; } = "";
    public string SenderName { get; init; } = "";
    public int MaxAttachmentMb { get; init; } = MailSettings.DefaultAttachmentMb;

    public MailProvider Provider { get; init; }
    public string GoogleClientId { get; init; } = "";

    /// <summary>Encrypted like the password.</summary>
    public string? ProtectedGoogleSecret { get; init; }

    /// <summary>Encrypted like the password.</summary>
    public string? ProtectedGoogleToken { get; init; }

    /// <summary>Address of the connected account; stays when the connection expired, to say which one it was.</summary>
    public string GoogleAccount { get; init; } = "";

    public bool GoogleExpired { get; init; }

    /// <summary>Where browsers reach the library, e.g. https://books.example.org. For the links in mails, and Google sends the admin back there.</summary>
    public string PublicUrl { get; init; } = "";
}

public enum GoogleState
{
    NotConnected,
    Connected,

    /// <summary>Google ended the connection.</summary>
    Expired,

    /// <summary>The connection is stored, but the key that encrypted it is gone.</summary>
    Unreadable,
}

public enum PasswordState
{
    None,
    Stored,

    /// <summary>A password is stored, but the key that encrypted it is gone.</summary>
    Unreadable,
}

/// <summary>The mail settings in use. A class, not a record: its text form must never contain the password.</summary>
public sealed class MailSettings
{
    public const int DefaultAttachmentMb = 25;

    /// <summary>Amazon's limit for a whole mail; see BookMailer.</summary>
    public const int MaxAttachmentMbLimit = 50;

    public bool Enabled { get; init; }
    public string Host { get; init; } = "";
    public int Port { get; init; } = 587;
    public MailSecurity Security { get; init; }
    public string UserName { get; init; } = "";
    public PasswordState PasswordState { get; init; }
    /// <summary>Sender when mail goes through SMTP.</summary>
    public string SmtpSender { get; init; } = "";
    public string SenderName { get; init; } = "";
    public int MaxAttachmentMb { get; init; } = DefaultAttachmentMb;
    public MailProvider Provider { get; init; }
    public string GoogleClientId { get; init; } = "";
    public PasswordState GoogleSecretState { get; init; }
    public GoogleState GoogleState { get; init; }
    public string GoogleAccount { get; init; } = "";
    public string PublicUrl { get; init; } = "";

    internal string? Password { get; init; }
    internal string? GoogleClientSecret { get; init; }
    internal string? GoogleRefreshToken { get; init; }

    /// <summary>Whom the mails come from.</summary>
    public string SenderAddress => Provider == MailProvider.Google ? GoogleAccount : SmtpSender;

    /// <summary>Largest file that can be sent: what the admin allows, and no more than Google takes.</summary>
    public long MaxAttachmentBytes => Math.Min(MaxAttachmentMb * 1024L * 1024, Provider == MailProvider.Google ? Mailer.FileSizeFor(GoogleMailSize) : long.MaxValue);

    /// <summary>
    /// 25 MB for personal accounts (https://support.google.com/mail/answer/6584); for others their administrator decides, and the API takes
    /// up to 35 MB (maxSize of messages.send in its discovery document). Both read on 2026-12-25.
    /// </summary>
    private long GoogleMailSize =>
        (GoogleAccount.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase) || GoogleAccount.EndsWith("@googlemail.com", StringComparison.OrdinalIgnoreCase) ? 25L : 35L) * 1024 * 1024;

    /// <summary>
    /// The one answer to "can this server send mail?". Everything that offers or does something with mail asks this.
    /// </summary>
    public bool Configured => Enabled && Complete;

    /// <summary>Everything needed is there, whether switched on or not.</summary>
    internal bool Complete => MailAddresses.IsValid(SenderAddress) && (Provider == MailProvider.Google
        ? GoogleClientId.Length > 0 && !string.IsNullOrEmpty(GoogleClientSecret) && !string.IsNullOrEmpty(GoogleRefreshToken)
        : Host.Length > 0 && (UserName.Length == 0 || !string.IsNullOrEmpty(Password)));
}

/// <summary>What an admin enters. The password is only ever read from here, never sent back.</summary>
/// <param name="Password">Null or empty keeps the stored one.</param>
public sealed class MailInput
{
    public bool Enabled { get; init; }
    public string? Host { get; init; }
    public int Port { get; init; }
    public MailSecurity Security { get; init; }
    public string? UserName { get; init; }
    public string? Password { get; init; }
    public bool RemovePassword { get; init; }
    public string? SenderAddress { get; init; }
    public string? SenderName { get; init; }
    public int? MaxAttachmentMb { get; init; }
    public MailProvider Provider { get; init; }
    public string? GoogleClientId { get; init; }

    /// <summary>Null or empty keeps the stored one, unless the client changed.</summary>
    public string? GoogleClientSecret { get; init; }
    public string? PublicUrl { get; init; }
}

public enum MailInputError
{
    Host,
    Port,
    Sender,
    AttachmentSize,
    Security,

    /// <summary>There is a user name, but no password.</summary>
    Password,

    /// <summary>The server changed, so the stored password must be entered again: it must not go to another server.</summary>
    PasswordAgain,
    GoogleClient,
    GoogleSecret,
    PublicUrl,

    /// <summary>The Google account is not connected.</summary>
    GoogleConnection,
}
