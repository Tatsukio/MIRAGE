using System;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ParaWorldStatus.Services;

/// <summary>
/// The address of the match webhook. It is not stored as plain text: <see cref="s_data"/> holds the address XOR-ed with
/// <see cref="s_key"/> and a position byte, so there is no "discord.com/api/webhooks" string in the sources or the exe.
/// This only hides it from a text search - whoever runs the code can still read it, so it is not a real secret. If the
/// webhook is misused, delete it in the Discord channel settings and encode a new one.
/// <para>To set it: run <c>ParaWorldStatus.exe --encode-webhook "https://discord.com/api/webhooks/..."</c>; it writes
/// the C# line for <see cref="s_data"/> to webhook_data.txt next to the exe. Paste that line here and build.</para>
/// Empty data = no webhook (nothing is sent).
/// </summary>
internal static class MatchWebhookAddress
{
    private static readonly byte[] s_key = [0x5A, 0xC3, 0x17, 0x9E, 0x2B, 0x66, 0xF1, 0x08, 0x94, 0x3D, 0xB7, 0x41, 0xE2, 0x0C, 0x7F, 0xD5];

    private static readonly byte[] s_data = [0x35, 0x93, 0x22, 0xB0, 0x23, 0xC4, 0x6B, 0xF5, 0x1F, 0x58, 0xED, 0x64, 0xEE, 0xFE, 0x86, 0x41, 0xEE, 0x58, 0x6B, 0x9F, 0x01, 0x7E, 0x1D, 0x85, 0x5C, 0x84, 0x2C, 0x3F, 0xBE, 0x33, 0x79, 0x2C, 0xD2, 0x36, 0xC3, 0x58, 0x03, 0x6A, 0x90, 0x4E, 0x23, 0xA3, 0x4B, 0x9E, 0xD7, 0x1F, 0x75, 0xB9, 0x1C, 0x60, 0x91, 0x66, 0xEF, 0x5B, 0x9F, 0x2E, 0xA0, 0x2F, 0x1F, 0xAD, 0x72, 0x9D, 0x38, 0xA5, 0x2D, 0xE6, 0xD4, 0x43, 0xF5, 0xF2, 0x6F, 0x5E, 0xD8, 0x27, 0xAD, 0xBD, 0x1E, 0x93, 0xD8, 0x41, 0x29, 0x96, 0x02, 0x86, 0xF1, 0x9E, 0x52, 0xDE, 0x1C, 0x73, 0xEB, 0x27, 0xC2, 0xA5, 0x8D, 0x73, 0xE2, 0xA8, 0x6C, 0xDA, 0x34, 0x6E, 0x21, 0xEA, 0x3F, 0x93, 0xF2, 0x24, 0xC2, 0x3E, 0x2F, 0x17, 0xA3, 0x7E, 0xAD, 0xD6, 0x6C, 0x7D, 0xC0, 0xD5, 0x41];


    /// <summary>The webhook address, or null if none is set.</summary>
    public static Uri? Get()
    {
        if (s_data.Length == 0)
        {
            return null;
        }
        string text = Decode(s_data);
        return Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttps) ? uri : null;
    }

    public static string Decode(byte[] p_Data)
    {
        byte[] text = new byte[p_Data.Length];
        for (int i = 0; i < p_Data.Length; i++)
        {
            text[i] = (byte)(p_Data[i] ^ s_key[i % s_key.Length] ^ (((i * 29) + 7) & 0xFF));
        }
        return Encoding.ASCII.GetString(text);
    }

    public static byte[] Encode(string p_Text)
    {
        byte[] text = Encoding.ASCII.GetBytes(p_Text);
        byte[] data = new byte[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            data[i] = (byte)(text[i] ^ s_key[i % s_key.Length] ^ (((i * 29) + 7) & 0xFF));
        }
        return data;
    }

    /// <summary>The C# line for <see cref="s_data"/>.</summary>
    public static string ToCSharp(string p_Address) =>
        "    private static readonly byte[] s_data = [" + string.Join(", ", Encode(p_Address).Select(static p_B => "0x" + p_B.ToString("X2", CultureInfo.InvariantCulture))) + "];";
}
