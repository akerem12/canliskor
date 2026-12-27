using System.Net;

namespace CanliSkor.Core.Accounts;

/// <summary>
/// What the mails say, in Turkish or English. The secret part of a link comes after a "#": browsers never send that
/// part to a server, so it can't end up in a log or in another site's statistics.
/// </summary>
internal static class AccountEmails
{
    public static EmailMessage Verify(string to, string siteUrl, string token, TimeSpan lifetime, string language) => language == "tr"
        ? Build(to, language, "CanlıSkor: e-posta adresini doğrula",
            $"Hesabını açmak için bu adresin sana ait olduğunu doğrula. Bağlantı {For(lifetime, language)} geçerli.",
            ("Adresimi doğrula", Link(siteUrl, "verify", token)),
            "Bu hesabı sen açmadıysan bu e-postayı yok say; doğrulanmayan hesap birkaç gün içinde silinir.")
        : Build(to, language, "CanlıSkor: confirm your e-mail address",
            $"Confirm that this address is yours to open your account. The link works for {For(lifetime, language)}.",
            ("Confirm my address", Link(siteUrl, "verify", token)),
            "If you didn't open this account, ignore this mail; an account nobody confirms is deleted within days.");

    public static EmailMessage Reset(string to, string siteUrl, string token, TimeSpan lifetime, string language) => language == "tr"
        ? Build(to, language, "CanlıSkor: yeni şifre belirle",
            $"Yeni bir şifre belirlemek için aşağıdaki bağlantıyı aç. Bağlantı {For(lifetime, language)} geçerli ve bir kez kullanılabilir.",
            ("Yeni şifre belirle", Link(siteUrl, "reset", token)),
            "Bunu sen istemediysen bir şey yapman gerekmez; şifren aynı kalır.")
        : Build(to, language, "CanlıSkor: choose a new password",
            $"Open the link below to choose a new password. It works for {For(lifetime, language)} and only once.",
            ("Choose a new password", Link(siteUrl, "reset", token)),
            "If you didn't ask for this, there is nothing to do; your password stays the same.");

    /// <summary>For somebody who registers an address that has an account. The page can't say so: it could be anyone asking.</summary>
    public static EmailMessage AlreadyRegistered(string to, string siteUrl, string token, TimeSpan lifetime, string language) => language == "tr"
        ? Build(to, language, "CanlıSkor: zaten bir hesabın var",
            $"Bu adresle yeni bir hesap açılmak istendi, ama zaten bir hesabın var. Şifreni hatırlıyorsan giriş yapabilirsin. Hatırlamıyorsan aşağıdaki bağlantıyla yenisini belirleyebilirsin; bağlantı {For(lifetime, language)} geçerli.",
            ("Yeni şifre belirle", Link(siteUrl, "reset", token)),
            "Bunu sen istemediysen bir şey yapman gerekmez; hesabın ve şifren aynı kalır.")
        : Build(to, language, "CanlıSkor: you already have an account",
            $"Somebody asked for a new account with this address, but you already have one. If you remember your password, just sign in. If not, the link below lets you choose a new one; it works for {For(lifetime, language)}.",
            ("Choose a new password", Link(siteUrl, "reset", token)),
            "If this wasn't you, there is nothing to do; your account and password stay the same.");

    public static EmailMessage PasswordChanged(string to, string siteUrl, string language) => language == "tr"
        ? Build(to, language, "CanlıSkor: şifren değişti",
            "Hesabının şifresi az önce değiştirildi ve diğer cihazlardaki oturumlar kapatıldı.",
            ("CanlıSkor'u aç", siteUrl),
            "Bunu sen yapmadıysan giriş ekranındaki \"Şifremi unuttum\" ile hemen yeni bir şifre belirle.")
        : Build(to, language, "CanlıSkor: your password has changed",
            "The password of your account was changed just now, and your other devices were signed out.",
            ("Open CanlıSkor", siteUrl),
            "If this wasn't you, choose a new password right away with \"Forgot password\" on the sign-in page.");

    private static string For(TimeSpan lifetime, string language)
    {
        var (count, turkish, english) = lifetime >= TimeSpan.FromHours(1)
            ? ((int)lifetime.TotalHours, "saat", "hour")
            : ((int)lifetime.TotalMinutes, "dakika", "minute");
        return language == "tr" ? $"{count} {turkish}" : $"{count} {english}{(count == 1 ? "" : "s")}";
    }

    private static string Link(string siteUrl, string page, string token) => $"{siteUrl.TrimEnd('/')}/?view=account&page={page}#token={token}";

    private static EmailMessage Build(string to, string language, string subject, string text, (string Label, string Url) button, string note)
    {
        var url = WebUtility.HtmlEncode(button.Url);
        var html = $"""
            <!doctype html><html lang="{language}"><body style="margin:0;padding:24px;background:#f3f4f6;font-family:Arial,sans-serif;color:#111827">
            <div style="max-width:480px;margin:0 auto;padding:24px;background:#ffffff;border-radius:12px">
            <p style="margin:0 0 16px;font-size:18px;font-weight:bold">CanlıSkor</p>
            <p style="margin:0 0 20px;line-height:1.5">{WebUtility.HtmlEncode(text)}</p>
            <p style="margin:0 0 20px"><a href="{url}" style="display:inline-block;padding:12px 20px;background:#15803d;color:#ffffff;border-radius:8px;text-decoration:none">{WebUtility.HtmlEncode(button.Label)}</a></p>
            <p style="margin:0;font-size:13px;line-height:1.5;color:#4b5563">{WebUtility.HtmlEncode(note)}</p>
            </div></body></html>
            """;
        return new EmailMessage(to, subject, $"{text}\n\n{button.Label}: {button.Url}\n\n{note}\n", html);
    }
}
