using Nopds.Domain.Text;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Identity;
using Nopds.Infrastructure.Settings;
using Nopds.Infrastructure.Uploads;
using Nopds.Web.Auth;

namespace Nopds.Web.Infrastructure;

/// <summary>Builds the catalog <see cref="Scope"/> for the current request (user access, language, duplicates).</summary>
public sealed class ScopeFactory(CurrentUser user, SettingsStore settings, UploadLibrary uploads, IHttpContextAccessor http)
{
    public string Language
    {
        get
        {
            var ctx = http.HttpContext;
            var q = ctx?.Request.Query["lang"].ToString();
            return UiLanguages.Match(q) ?? UiLanguages.Match(user.Language)
                   ?? UiLanguages.FromAcceptLanguage(ctx?.Request.Headers.AcceptLanguage.ToString());
        }
    }

    public Scope Create(int? libraryId = null, bool? hideDuplicates = null) => new(
        user.IsAdmin ? null : uploads.Extend(user.AllowedLibraries),
        libraryId,
        hideDuplicates ?? user.HideDuplicates ?? settings.Current.HideDuplicates,
        settings.Current.PreferredFormats,
        Language,
        user.Id,
        user.IsAdmin);

    /// <summary>What <paramref name="account"/> may see, for clients that sign in without a principal (KOReader sync).</summary>
    public Scope For(AppUser account) => new(
        account.IsAdmin ? null : uploads.Extend(account.AllowedLibraryIds),
        null,
        HideDuplicates: false,
        settings.Current.PreferredFormats,
        Language,
        account.Id,
        account.IsAdmin);
}
