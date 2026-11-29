using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace BudgetBuddy.Data
{
    /// <summary>
    /// Creates the SQLite database file and tables when they do not exist yet.
    /// Users / group members never have to create anything manually.
    /// </summary>
    public static class DatabaseInitializer
    {
        public const string DatabaseFileName = "budgetbuddy.db";

        /// <summary>
        /// %LOCALAPPDATA%\BudgetBuddy\budgetbuddy.db
        /// Stored outside the project folder so it is never committed to Git
        /// and is not wiped by a rebuild (bin/obj).
        /// </summary>
        public static string GetDefaultDatabasePath()
        {
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BudgetBuddy");
            return Path.Combine(folder, DatabaseFileName);
        }

        public static string BuildConnectionString(string databasePath)
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                ForeignKeys = true
            };
            return builder.ToString();
        }

        /// <summary>
        /// Makes sure the folder, file and all tables exist.
        /// Returns PRAGMA user_version: 0 means a brand-new database
        /// that still needs the default / sample data.
        /// </summary>
        public static int EnsureCreated(string connectionString, string databasePath)
        {
            string directory = Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (var connection = new SqliteConnection(connectionString))
            {
                connection.Open();

                using (var create = connection.CreateCommand())
                {
                    create.CommandText = DatabaseHelper.SqliteSchemaScript;
                    create.ExecuteNonQuery();
                }

                using (var version = connection.CreateCommand())
                {
                    version.CommandText = "PRAGMA user_version;";
                    return Convert.ToInt32(version.ExecuteScalar());
                }
            }
        }
    }
}
