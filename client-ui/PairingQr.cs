using QRCoder;

namespace Yuva;

internal static class PairingQr
{
    public static Bitmap Render(string code)
    {
        using var data = QRCodeGenerator.GenerateQrCode(code, QRCodeGenerator.ECCLevel.Q);
        using var renderer = new PngByteQRCode(data);
        using var stream = new MemoryStream(renderer.GetGraphic(5), writable: false);
        using var image = Image.FromStream(stream);
        return new Bitmap(image);
    }
}
