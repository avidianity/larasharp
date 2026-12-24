namespace Larasharp.Framework.OAuth;

internal static class PlainText
{
    /// <summary>Checks that every database and JSON writer can store the text: it has no NUL character and no lone surrogate.</summary>
    internal static bool IsStorable(string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] == '\0')
                return false;
            if (!char.IsSurrogate(value[index]))
                continue;
            if (!char.IsSurrogatePair(value, index))
                return false;
            index++;
        }

        return true;
    }
}
