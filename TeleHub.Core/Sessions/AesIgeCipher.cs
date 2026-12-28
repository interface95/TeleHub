using System.Security.Cryptography;

namespace TeleHub.Core.Sessions;

internal static class AesIgeCipher
{
    public static byte[] Decrypt(ReadOnlySpan<byte> cipherText, ReadOnlySpan<byte> key, ReadOnlySpan<byte> iv)
    {
        if (cipherText.Length == 0 || (cipherText.Length & 15) != 0)
        {
            return [];
        }

        if (key.Length != 32 || iv.Length != 32)
        {
            return [];
        }

        using var aes = Aes.Create();
        aes.Key = key.ToArray();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        using var decryptor = aes.CreateDecryptor();

        var plain = new byte[cipherText.Length];
        Span<byte> prevCipher = stackalloc byte[16];
        Span<byte> prevPlain = stackalloc byte[16];
        Span<byte> xored = stackalloc byte[16];
        Span<byte> decryptedBlock = stackalloc byte[16];

        iv[..16].CopyTo(prevCipher);
        iv.Slice(16, 16).CopyTo(prevPlain);

        var inputBlock = new byte[16];
        var outputBlock = new byte[16];

        for (var offset = 0; offset < cipherText.Length; offset += 16)
        {
            var curCipher = cipherText.Slice(offset, 16);
            for (var i = 0; i < 16; i++)
            {
                xored[i] = (byte)(curCipher[i] ^ prevPlain[i]);
            }

            xored.CopyTo(inputBlock);
            decryptor.TransformBlock(inputBlock, 0, 16, outputBlock, 0);
            outputBlock.CopyTo(decryptedBlock);

            var curPlain = plain.AsSpan(offset, 16);
            for (var i = 0; i < 16; i++)
            {
                curPlain[i] = (byte)(decryptedBlock[i] ^ prevCipher[i]);
            }

            curCipher.CopyTo(prevCipher);
            curPlain.CopyTo(prevPlain);
        }

        return plain;
    }

    public static byte[] Encrypt(ReadOnlySpan<byte> plainText, ReadOnlySpan<byte> key, ReadOnlySpan<byte> iv)
    {
        if (plainText.Length == 0 || (plainText.Length & 15) != 0)
        {
            throw new ArgumentException("IGE 明文长度必须为 16 的正整数倍", nameof(plainText));
        }

        if (key.Length != 32 || iv.Length != 32)
        {
            throw new ArgumentException("IGE 密钥和 IV 必须为 32 字节");
        }

        using var aes = Aes.Create();
        aes.Key = key.ToArray();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        using var encryptor = aes.CreateEncryptor();

        var cipher = new byte[plainText.Length];
        Span<byte> prevCipher = stackalloc byte[16];
        Span<byte> prevPlain = stackalloc byte[16];
        Span<byte> xored = stackalloc byte[16];

        iv[..16].CopyTo(prevCipher);
        iv.Slice(16, 16).CopyTo(prevPlain);

        var inputBlock = new byte[16];
        var outputBlock = new byte[16];

        for (var offset = 0; offset < plainText.Length; offset += 16)
        {
            var curPlain = plainText.Slice(offset, 16);
            for (var i = 0; i < 16; i++)
            {
                xored[i] = (byte)(curPlain[i] ^ prevCipher[i]);
            }

            xored.CopyTo(inputBlock);
            encryptor.TransformBlock(inputBlock, 0, 16, outputBlock, 0);

            var curCipher = cipher.AsSpan(offset, 16);
            for (var i = 0; i < 16; i++)
            {
                curCipher[i] = (byte)(outputBlock[i] ^ prevPlain[i]);
            }

            curCipher.CopyTo(prevCipher);
            curPlain.CopyTo(prevPlain);
        }

        return cipher;
    }
}
