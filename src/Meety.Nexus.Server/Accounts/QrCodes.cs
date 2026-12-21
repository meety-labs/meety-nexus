using QRCoder;

namespace Meety.Nexus.Server.Accounts;

/// <summary>QR codes, made here: no other service learns the link.</summary>
public static class QrCodes
{
    /// <summary>Pixels per module, enough to print and to scan from a screen.</summary>
    private const int ModulePixels = 8;

    /// <summary>Dark on light with a quiet zone, as cameras need it.</summary>
    public static byte[] Png(string text)
    {
        using QRCodeGenerator generator = new();
        using QRCodeData data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        using PngByteQRCode picture = new(data);
        return picture.GetGraphic(ModulePixels);
    }

    /// <summary>For an <c>img</c> element.</summary>
    public static string DataUrl(string text) => "data:image/png;base64," + Convert.ToBase64String(Png(text));
}
