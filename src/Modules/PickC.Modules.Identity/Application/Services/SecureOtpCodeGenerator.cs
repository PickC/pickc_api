using System.Globalization;
using System.Security.Cryptography;

namespace PickC.Modules.Identity.Application.Services;

public interface IOtpCodeGenerator
{
    string Generate(int length = 6);
}

public sealed class SecureOtpCodeGenerator : IOtpCodeGenerator
{
    public string Generate(int length = 6)
    {
        if (length != 6)
            throw new ArgumentOutOfRangeException(nameof(length), "Only six-digit OTPs are supported.");

        return FormatOtp(RandomNumberGenerator.GetInt32(0, 1_000_000));
    }

    public static string FormatOtp(int numericOtp)
    {
        if (numericOtp is < 0 or > 999_999)
            throw new ArgumentOutOfRangeException(nameof(numericOtp));

        return numericOtp.ToString("D6", CultureInfo.InvariantCulture);
    }
}
