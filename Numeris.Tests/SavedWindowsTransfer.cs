using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Data.Sqlite;
using Numeris.Helpers;
using Numeris.Services.Database;
using Numeris.Services.Secrets;
using Numeris.Services.Settings;

internal static class SavedWindowsTransfer
{
    public static void Run(string destination)
    {
        var phrase = (Console.ReadLine() ?? "").ToCharArray();
        try
        {
            if (phrase.Length < 12) throw new ArgumentException("Passphrase is missing");
            WinRT.ComWrappersSupport.InitializeComWrappers();
            var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = AppPaths.DatabasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
            source.Open();
            using var database = (SqliteDatabase)RuntimeHelpers.GetUninitializedObject(typeof(SqliteDatabase));
            typeof(SqliteDatabase).GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(database, source);
            typeof(SqliteDatabase).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(database, new SemaphoreSlim(1, 1));
            new AndroidReportExporter(database).ExportAsync(destination, phrase,
                credentials: new CredentialVault(), settings: new SettingsStore().Load()).GetAwaiter().GetResult();
            Console.WriteLine("Encrypted Windows data export saved. Source opened read-only.");
        }
        finally { Array.Clear(phrase); }
    }
}
