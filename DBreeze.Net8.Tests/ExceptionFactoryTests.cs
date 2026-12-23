using DBreeze;
using DBreeze.Exceptions;
using Code = DBreeze.Exceptions.DBreezeException.eDBreezeExceptions;

internal static class ExceptionFactoryTests
{
    private sealed class BrokenDescription : Exception
    {
        public override string ToString() => throw new InvalidOperationException("rendering failed");
    }

    private static void Check(Exception actual, Exception cause, string message = null)
    {
        if (actual.GetType() != typeof(DBreezeException) ||
            !ReferenceEquals(actual.InnerException, cause) ||
            (message != null && actual.Message != message))
            throw new Exception($"Unexpected wrapper or cause for {actual.Message}");
    }

    internal static void Run()
    {
        const string prefix = "Transaction registration table for Write failed!";
        const Code registration = Code.TRANSACTION_TABLE_WRITE_REGISTRATION_FAILED;
        var cause = new InvalidOperationException("{\"table\":\"T{1}Ж\"}");
        foreach (Code code in Enum.GetValues<Code>().Append((Code)(-1)).Append((Code)int.MaxValue))
        {
            Check(DBreezeException.Throw(code), null);
            Check(DBreezeException.Throw(code, null), null);
            Check(DBreezeException.Throw(code, cause), cause);
            Check(DBreezeException.Throw(code, null, null), null);
            Check(DBreezeException.Throw(code, "T{1}Ж", cause), cause);
        }

        Check(DBreezeException.Throw(cause), cause, "Database operation failed!");
        Check(DBreezeException.Throw((Exception)null), null, "Database operation failed!");
        Check(DBreezeException.Throw(Code.GENERAL_EXCEPTION_DB_OPERABLE, "T{1}Ж", cause), cause, "T{1}Ж");
        Check(DBreezeException.Throw(Code.TABLE_IS_NOT_OPEARABLE, "T{1}Ж", cause), cause,
            "Table \"T{1}Ж\" is not operable!");
        Check(DBreezeException.Throw(Code.UNKNOWN, cause), cause, "Unknown mistake occured");
        Check(DBreezeException.Throw((Code)999, cause), cause, "Unknown mistake occured");
        Check(DBreezeException.Throw(registration), null, prefix);
        foreach (var text in new[] { "{", "}", "{{x}}", "{0}", "{1:N}", cause.Message, "test" })
        {
            var error = new InvalidOperationException(text, cause);
            Check(DBreezeException.Throw(registration, error), error, prefix + " " + error);
        }

        var broken = new BrokenDescription();
        Check(DBreezeException.Throw(registration, broken), broken, prefix + " " + broken.GetType().FullName);
        var combine = typeof(DBreezeException).GetMethod("CombineFailures",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        foreach (var pair in new (Exception first, Exception second)[] { (cause, broken), (broken, cause) })
        {
            var both = (Exception)combine.Invoke(null, new object[] { pair.first, pair.second });
            if (!ReferenceEquals(both.InnerException, pair.first) ||
                !both.Message.Contains(broken.GetType().FullName) || !both.Message.Contains(cause.Message))
                throw new Exception("Lost failure while reporting cleanup");
            Check(DBreezeException.Throw(registration, both), both, prefix + " " +
                (pair.first == broken ? typeof(Exception).FullName : both.ToString()));
        }

        using var db = new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY });
        using (var unreserved = db.GetTransaction())
        {
            unreserved.Insert("left", "a", 9);
            try
            {
                unreserved.Insert("right{0}", "b", 9);
                throw new Exception("Missing reservation accepted");
            }
            catch (DBreezeException error)
            {
                if (error.InnerException == null || !error.InnerException.Message.Contains("right{0}"))
                    throw;
                Check(error, error.InnerException, prefix + " " + error.InnerException);
            }
        }

        using var tx = db.GetTransaction();
        tx.SynchronizeTables("left", "right");
        tx.Insert("left", "a", 1);
        tx.Insert("right", "bb", 2);
        tx.Commit();
        var tables = new HashSet<string> { "left", "right" };
        foreach (var rows in new[] {
            tx.Multi_SelectForwardFromTo<string, int>(tables, "a", true, "z", true),
            tx.Multi_SelectBackwardFromTo<string, int>(tables, "z", true, "a", true) })
        {
            try
            {
                _ = rows.ToArray();
                throw new Exception("Merge accepted mismatched key widths");
            }
            catch (DBreezeException error)
            {
                Check(error, null, "Keys in tables have different sizes!");
            }
        }
        tx.Insert("left", "c", 3);
        tx.Commit();
        if (tx.Select<string, int>("left", "c").Value != 3 || tx.Select<string, int>("right", "bb").Value != 2)
            throw new Exception("Read failure changed the transaction");
    }
}
