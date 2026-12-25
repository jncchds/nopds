namespace Nopds.Mail;

public enum MailSecurity
{
    StartTls = 0,

    /// <summary>TLS from the first byte (usually port 465).</summary>
    Tls = 1,

    /// <summary>No encryption, also for the password.</summary>
    None = 2,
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
    public string SenderAddress { get; init; } = "";
    public string SenderName { get; init; } = "";
    public int MaxAttachmentMb { get; init; } = DefaultAttachmentMb;

    internal string? Password { get; init; }

    public long MaxAttachmentBytes => MaxAttachmentMb * 1024L * 1024;

    /// <summary>
    /// The one answer to "can this server send mail?". Everything that offers or does something with mail asks this.
    /// </summary>
    public bool Configured => Enabled && Complete;

    /// <summary>Everything needed is there, whether switched on or not.</summary>
    internal bool Complete => Host.Length > 0 && MailAddresses.IsValid(SenderAddress) && (UserName.Length == 0 || !string.IsNullOrEmpty(Password));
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
}
