// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 实例传输热点抽象：定义跨设备无线传输实例所需的热点能力接口。
//
// Instance  transfer  hotspot  abstraction:  defines  the  hotspot  capability 
// interface  required  for  cross-device  wireless  instance  transfer.
// ============================================================================

using System.Security.Cryptography;
using QRCoder;

namespace CMCLauncher;

// 传输热点：封装跨设备无线传输所需的 Wi-Fi 热点凭据与停止回调，
// 支持生成连接二维码，并在释放时安全地停止热点。
// Transfer hotspot: wraps the Wi-Fi hotspot credentials and stop callback needed for
// cross-device wireless transfer, supports generating a connection QR code, and
// safely stops the hotspot on disposal.
public sealed class TransferHotspot(string name, string password, Func<Task> stop) : IAsyncDisposable
{
    // 停止热点的回调；释放时通过 Interlocked 原子取出，确保只执行一次。
    // The stop-hotspot callback; atomically taken on disposal via Interlocked to run only once.
    Func<Task>? release = stop;

    public string Name { get; } = name;
    public string Password { get; } = password;

    // 生成随机热点凭据：名称带 CMCLauncher- 前缀（4 字节随机），密码为 8 字节随机十六进制。
    // Generates random hotspot credentials: a name with the CMCLauncher- prefix (4 random bytes)
    // and a password of 8 random hex bytes.
    public static (string Name, string Password) CreateCredentials() =>
        ("CMCLauncher-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)),
            Convert.ToHexString(RandomNumberGenerator.GetBytes(8)));

    // 生成 Wi-Fi 连接二维码（PNG 字节），扫码即可加入热点。
    // Generates a Wi-Fi connection QR code (PNG bytes) that joins the hotspot when scanned.
    public byte[] ConnectionQrCode()
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(
            $"WIFI:T:WPA;S:{Escape(Name)};P:{Escape(Password)};;", QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(data);
        return qr.GetGraphic(5);
    }

    // 转义 Wi-Fi 配置字符串中的特殊字符（\ ; , : "），避免破坏 WIFI: 协议格式。
    // Escapes special characters (\ ; , : ") in the Wi-Fi config string to preserve the WIFI: format.
    static string Escape(string value) =>
        string.Concat(value.Select(character =>
            character is '\\' or ';' or ',' or ':' or '"' ? "\\" + character : character.ToString()));

    // 释放时调用停止回调关闭热点；Interlocked.Exchange 保证幂等。
    // Invokes the stop callback to close the hotspot on disposal; Interlocked.Exchange guarantees idempotency.
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref release, null) is { } close)
            await close();
    }
}
