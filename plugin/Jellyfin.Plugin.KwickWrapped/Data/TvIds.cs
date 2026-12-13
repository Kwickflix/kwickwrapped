using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.KwickWrapped.Data;

/// <summary>
/// The private "version id" a member's player is given for the recap video (added in 1.1.0.0).
/// Every TV app plays a video by asking Jellyfin for the video plus the id of the version it was
/// told about. The plugin tells each member a different id: their Jellyfin user id, scrambled
/// with a key only this server has. When a player then asks for that id, the plugin unscrambles
/// it and knows whose video to send, even from a player that sends no sign-in with the request.
/// Nobody can work out another member's id: without the key it is just a random-looking number.
/// </summary>
public static class TvIds
{
    /// <summary>The id handed to this member's player.</summary>
    public static Guid Personal(string statsKey, int year, Guid userId)
    {
        using var aes = Cipher(statsKey, year);
        return new Guid(aes.EncryptEcb(userId.ToByteArray(), PaddingMode.None));
    }

    /// <summary>
    /// Whose id this would be. For an id the plugin never handed out the answer is a meaningless
    /// number that matches no account, so the caller must check the account exists.
    /// </summary>
    public static Guid Owner(string statsKey, int year, Guid personal)
    {
        using var aes = Cipher(statsKey, year);
        return new Guid(aes.DecryptEcb(personal.ToByteArray(), PaddingMode.None));
    }

    private static Aes Cipher(string statsKey, int year)
    {
        var aes = Aes.Create();
        aes.Key = SHA256.HashData(Encoding.UTF8.GetBytes("kww-tv-id|" + year.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + statsKey));
        return aes;
    }
}
