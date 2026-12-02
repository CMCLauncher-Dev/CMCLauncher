// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 皮肤导入与姿态：定义皮肤预览渲染可用的肢体动画姿态（站立、行走、奔跑、挥手）及皮肤导入逻辑。
//
// Skin  import  and  poses:  defines  limb  animation  poses  (standing, 
// walking,  running,  waving)  available  for  the  skin  preview  renderer, 
// plus  skin  import  logic.
// ============================================================================

using System.Buffers.Binary;
using System.Net.Http.Headers;

namespace CMCLauncher;

/// <summary>
/// Limb animation poses available for the skin preview renderer.
/// <list type="bullet">
/// <item><b>Standing</b> — neutral idle pose, no limb rotation.</item>
/// <item><b>Walking</b> — legs and arms swing with a 0.52 rad stride.</item>
/// <item><b>Running</b> — larger 0.96 rad stride.</item>
/// <item><b>Waving</b> — left arm rolled outward at the shoulder (≈ −135°).</item>
/// </list>
/// </summary>
public enum SkinPose { Standing, Walking, Running, Waving }

/// <summary>
/// Handles the full lifecycle of a Minecraft skin: validation, local file reading,
/// remote downloading, preview rendering, and uploading to the official
/// Minecraft Services API.
/// </summary>
public static class SkinImport
{
    /// <summary>
    /// Maximum allowed skin file size in bytes (1 MB).
    /// Standard skins are typically 1–4 KB; this cap guards against accidental
    /// or maliciously large uploads.
    /// </summary>
    const int MaximumBytes = 1024 * 1024;

    /// <summary>
    /// Dedicated HTTP client for downloading skins from user-supplied URLs.
    /// Redirects are disabled to prevent open-redirect abuse, and a 15-second
    /// timeout bounds the wait for slow or unresponsive hosts.
    /// </summary>
    static readonly HttpClient imports = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    /// <summary>
    /// Output dimension (in pixels) of the rendered skin preview image.
    /// The preview is always a square of this size.
    /// </summary>
    public const int PreviewSize = 256;

    /// <summary>
    /// Renders a 256×256 RGBA preview of the given skin texture using the
    /// software 3D renderer (<see cref="SkinPreviewRenderer"/>).
    /// <para>
    /// <paramref name="texture"/> — raw RGBA skin atlas (64×32 or 64×64).
    /// <paramref name="height"/> — atlas height: 32 (classic) or 64 (modern).
    /// <paramref name="slim"/> — whether the skin uses slim (Alex) arms.
    /// <paramref name="yaw"/> / <paramref name="pitch"/> — camera rotation in radians
    ///    (defaults give a pleasant three-quarter view).
    /// <paramref name="pose"/> — limb animation pose.
    /// </para>
    /// </summary>
    public static byte[] RenderPreview(
        byte[] texture, int height, bool slim, float yaw = .52f, float pitch = .24f,
        SkinPose pose = SkinPose.Standing
    ) =>
        SkinPreviewRenderer.Render(texture, height, slim, PreviewSize, yaw, pitch, pose);

    /// <summary>
    /// Validates that a byte span is a standard Minecraft skin PNG by inspecting
    /// the PNG header directly (no full decode required).
    /// <para>
    /// Checks performed:
    /// <ol>
    /// <li>Total length is between 33 bytes (minimum PNG) and 1 MB.</li>
    /// <li>Bytes 0–7 match the PNG signature <c>89 50 4E 47 0D 0A 1A 0A</c>.</li>
    /// <li>Bytes 8–11 (IHDR chunk length) equal 13 — the fixed size of the IHDR payload.</li>
    /// <li>Bytes 12–15 spell <c>IHDR</c> — the first chunk must be the image header.</li>
    /// <li>Bytes 16–19 (image width) equal 64 — the fixed atlas width.</li>
    /// <li>Bytes 20–23 (image height) are 32 (classic) or 64 (modern).</li>
    /// </ol>
    /// </para>
    /// </summary>
    public static bool IsStandardSkin(ReadOnlySpan<byte> png) =>
        png.Length is >= 33 and <= MaximumBytes
        && png[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
        && BinaryPrimitives.ReadUInt32BigEndian(png[8..12]) == 13
        && png[12..16].SequenceEqual("IHDR"u8)
        && BinaryPrimitives.ReadUInt32BigEndian(png[16..20]) == 64
        && BinaryPrimitives.ReadUInt32BigEndian(png[20..24]) is 32 or 64;

    /// <summary>
    /// Reads a skin from an arbitrary stream (file picker, clipboard, etc.),
    /// enforcing the 1 MB size cap and validating the PNG header.
    /// <para>
    /// Data is buffered in 8 KB chunks; the read aborts immediately if the
    /// accumulated size would exceed <see cref="MaximumBytes"/>.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// Thrown when the data exceeds 1 MB or is not a 64×32 / 64×64 PNG.
    /// </exception>
    public static async Task<byte[]> Read(Stream source, CancellationToken ct)
    {
        using var image = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await source.ReadAsync(buffer, ct)) != 0)
        {
            // Enforce the size cap incrementally to avoid buffering unbounded data.
            if (image.Length + count > MaximumBytes)
                throw new InvalidDataException("Skin file must be 1 MB or smaller.");
            image.Write(buffer, 0, count);
        }
        var bytes = image.ToArray();
        if (!IsStandardSkin(bytes))
            throw new InvalidDataException("Select a 64×64 or 64×32 PNG skin.");
        return bytes;
    }

    /// <summary>
    /// Downloads a skin from a user-supplied URL and validates it.
    /// <para>
    /// Security constraints:
    /// <list type="bullet">
    /// <li>The URL must be an absolute <b>HTTPS</b> URI (no HTTP, no file://, etc.).</li>
    /// <li>Embedded credentials (user:pass@host) are rejected.</li>
    /// <li>Redirects are disabled on the HTTP client to prevent open-redirect abuse.</li>
    /// <li>A 15-second deadline covers both the header and body reads.</li>
    /// <li>The <c>Content-Length</c> header is checked before streaming the body.</li>
    /// </list>
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentException">The URL is not a valid absolute HTTPS link.</exception>
    /// <exception cref="IOException">The server returned a non-success status code.</exception>
    /// <exception cref="InvalidDataException">The response exceeds 1 MB or is not a valid skin PNG.</exception>
    public static async Task<byte[]> Download(string url, CancellationToken ct)
    {
        // Require a well-formed absolute HTTPS URL without embedded credentials.
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0)
            throw new ArgumentException("Enter a direct HTTPS link to a PNG skin.");
        // Link the caller's cancellation with a hard 15-second deadline.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        // Read only headers first so we can validate status and size before streaming.
        using var response = await imports.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (!response.IsSuccessStatusCode)
            throw new IOException("Could not download the skin. Use a direct HTTPS image link.");
        // Early rejection based on the declared content length (when present).
        if (response.Content.Headers.ContentLength > MaximumBytes)
            throw new InvalidDataException("Skin file must be 1 MB or smaller.");
        await using var source = await response.Content.ReadAsStreamAsync(deadline.Token);
        // Stream the body through Read(), which enforces the size cap and validates the PNG.
        return await Read(source, deadline.Token);
    }

    /// <summary>
    /// Uploads a validated skin to the official Minecraft Services API and applies
    /// it to the specified account's profile.
    /// <para>
    /// Steps:
    /// <ol>
    /// <li>Verify the account is a Microsoft account with a verified Minecraft Java profile.</li>
    /// <li>Re-validate the PNG and check slim-arm compatibility (slim requires 64×64).</li>
    /// <li>Read the OAuth access token from the credential vault.</li>
    /// <li>POST a multipart form to <c>/minecraft/profile/skins</c> with the
    ///     <c>variant</c> (slim/classic) and the PNG file.</li>
    /// </ol>
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The account is not a verified Minecraft Java account, or no access token is available.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The PNG is not a standard skin, or slim arms were requested for a 64×32 skin.
    /// </exception>
    /// <exception cref="IOException">The Minecraft API rejected the upload.</exception>
    public static async Task Apply(
        LauncherCore core, Account account, byte[] png, bool slim, CancellationToken ct
    )
    {
        // Only verified Microsoft accounts with a Minecraft Java profile can receive skins.
        if (account.Type != "microsoft" || !MicrosoftAuth.IsVerifiedMinecraftPlayer(account))
            throw new InvalidOperationException("Select a verified Minecraft Java account.");
        if (!IsStandardSkin(png))
            throw new InvalidDataException("Select a 64×64 or 64×32 PNG skin.");
        // Slim (Alex) arms only exist in the 64×64 atlas layout; a 64×32 skin has no
        // dedicated right-arm/leg regions for the slim model.
        if (slim && BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4)) == 32)
            throw new InvalidDataException("Slim arms require a 64×64 skin.");
        // Retrieve the OAuth access token used to authenticate the API call.
        var token = CredentialVault.Read(account).S("accessToken");
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Refresh the Minecraft account before applying the skin.");
        // Build the authenticated POST request to the skin upload endpoint.
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "https://api.minecraftservices.com/minecraft/profile/skins");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        // Multipart form: "variant" selects the arm model; "file" carries the PNG.
        var form = new MultipartFormDataContent();
        request.Content = form;
        form.Add(new StringContent(slim ? "slim" : "classic"), "variant");
        var file = new ByteArrayContent(png);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "skin.png");
        using var response = await core.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"Minecraft rejected the skin upload ({(int)response.StatusCode}).");
    }
}