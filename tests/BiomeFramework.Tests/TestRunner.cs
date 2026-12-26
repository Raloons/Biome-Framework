namespace BiomeFramework.Tests;

public sealed class SkipTestException(string reason) : Exception(reason);
public sealed class AssertionException(string message) : Exception(message);

public static class Check
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new AssertionException(message);
    }

    public static void False(bool condition, string message) => True(!condition, message);

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionException((message is null ? "" : message + ": ") + $"expected '{expected}', got '{actual}'");
    }

    public static void Contains(string haystack, string needle, string? message = null)
    {
        if (!haystack.Contains(needle, StringComparison.Ordinal))
            throw new AssertionException((message is null ? "" : message + ": ") + $"expected to find '{needle}' in '{Trim(haystack)}'");
    }

    public static void NotContains(string haystack, string needle, string? message = null)
    {
        if (haystack.Contains(needle, StringComparison.Ordinal))
            throw new AssertionException((message is null ? "" : message + ": ") + $"did not expect '{needle}' in '{Trim(haystack)}'");
    }

    public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual, string? message = null)
    {
        if (!expected.SequenceEqual(actual))
            throw new AssertionException((message is null ? "" : message + ": ") + $"expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
    }

    public static TException Throws<TException>(Action action, string? messageContains = null) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            if (messageContains is not null && !ex.Message.Contains(messageContains, StringComparison.Ordinal))
                throw new AssertionException($"exception message '{Trim(ex.Message)}' did not contain '{messageContains}'");
            return ex;
        }
        catch (Exception ex)
        {
            throw new AssertionException($"expected {typeof(TException).Name}, got {ex.GetType().Name}: {Trim(ex.Message)}");
        }
        throw new AssertionException($"expected {typeof(TException).Name}, but nothing was thrown");
    }

    private static string Trim(string text) => text.Length <= 400 ? text.Replace("\r", "").Replace("\n", " | ") : text[..400].Replace("\r", "").Replace("\n", " | ") + "...";
}

public sealed class TestRunner
{
    private int passed, failed, skipped;

    public void Case(string name, Action body)
    {
        try
        {
            body();
            passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (SkipTestException ex)
        {
            skipped++;
            Console.WriteLine("SKIP " + name + " | " + ex.Message);
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("FAIL " + name + " | " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    public int Finish()
    {
        Console.WriteLine();
        Console.WriteLine($"{passed} passed, {failed} failed, {skipped} skipped");
        return failed == 0 ? 0 : 1;
    }
}
