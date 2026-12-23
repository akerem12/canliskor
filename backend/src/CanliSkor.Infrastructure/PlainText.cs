using System.Globalization;
using System.Text;

namespace CanliSkor.Infrastructure;

internal static class PlainText
{
    /// <summary>"Hülkenberg" to "hulkenberg": lower case letters without accents, and digits; for comparing names.</summary>
    public static string Of(string name)
    {
        var plain = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (c is 'ø' or 'Ø')
            {
                plain.Append('o');
            }
            else if (c is 'ß')
            {
                plain.Append("ss");
            }
            else if (char.IsLetterOrDigit(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                plain.Append(char.ToLowerInvariant(c));
            }
        }

        return plain.ToString();
    }
}
