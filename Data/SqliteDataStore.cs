using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;
using BudgetBuddy.Interfaces;
using BudgetBuddy.Models;

namespace BudgetBuddy.Data
{
    /// <summary>
    /// SQLite-backed replacement for InMemoryDataStore.
    /// Same IDataRepository contract, same behavior; data now survives app restarts.
    /// Money is stored as integer centavos (see DatabaseHelper.ToCentavos / FromCentavos),
    /// dates as "yyyy-MM-dd" text.
    /// </summary>
    public class SqliteDataStore : IDataRepository
    {
        private const string DateFormat = "yyyy-MM-dd";

        private readonly string _connectionString;

        public string DatabasePath { get; }

        public SqliteDataStore() : this(DatabaseInitializer.GetDefaultDatabasePath())
        {
        }

        public SqliteDataStore(string databasePath)
        {
            DatabasePath = databasePath;
            _connectionString = DatabaseInitializer.BuildConnectionString(databasePath);

            int version = DatabaseInitializer.EnsureCreated(_connectionString, databasePath);
            if (version == 0)
                ResetSampleData(); // first run only: preset categories + sample data
        }

        // ------------------------------------------------------------------
        // Low-level helpers
        // ------------------------------------------------------------------

        private SqliteConnection Open()
        {
            var connection = new SqliteConnection(_connectionString);
            connection.Open();
            return connection;
        }

        private static SqliteCommand CreateCommand(SqliteConnection connection, SqliteTransaction transaction, string sql, object[] nameValuePairs)
        {
            SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.Transaction = transaction;
            for (int i = 0; i + 1 < nameValuePairs.Length; i += 2)
                cmd.Parameters.AddWithValue((string)nameValuePairs[i], nameValuePairs[i + 1] ?? DBNull.Value);
            return cmd;
        }

        private static int Exec(SqliteConnection connection, SqliteTransaction transaction, string sql, params object[] nameValuePairs)
        {
            using (var cmd = CreateCommand(connection, transaction, sql, nameValuePairs))
                return cmd.ExecuteNonQuery();
        }

        private static object Scalar(SqliteConnection connection, SqliteTransaction transaction, string sql, params object[] nameValuePairs)
        {
            using (var cmd = CreateCommand(connection, transaction, sql, nameValuePairs))
                return cmd.ExecuteScalar();
        }

        private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params object[] nameValuePairs)
        {
            var results = new List<T>();
            using (var connection = Open())
            using (var cmd = CreateCommand(connection, null, sql, nameValuePairs))
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                    results.Add(map(reader));
            }
            return results;
        }

        private T QueryOne<T>(string sql, Func<SqliteDataReader, T> map, params object[] nameValuePairs) where T : class
        {
            using (var connection = Open())
            using (var cmd = CreateCommand(connection, null, sql, nameValuePairs))
            using (var reader = cmd.ExecuteReader())
            {
                return reader.Read() ? map(reader) : null;
            }
        }

        private int InsertAndGetId(string sql, params object[] nameValuePairs)
        {
            using (var connection = Open())
            using (var cmd = CreateCommand(connection, null, sql + "; SELECT last_insert_rowid();", nameValuePairs))
                return Convert.ToInt32(cmd.ExecuteScalar());
        }

        private int ExecuteNonQuery(string sql, params object[] nameValuePairs)
        {
            using (var connection = Open())
                return Exec(connection, null, sql, nameValuePairs);
        }

        private static string ToDb(DateTime date) => date.Date.ToString(DateFormat, CultureInfo.InvariantCulture);
        private static DateTime FromDb(string text) => DateTime.ParseExact(text, DateFormat, CultureInfo.InvariantCulture);
        private static string GetStringOrNull(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
        private static int GetInt(SqliteDataReader r, int i) => (int)r.GetInt64(i);
        private static decimal GetMoney(SqliteDataReader r, int i) => DatabaseHelper.FromCentavos(r.GetInt64(i));

        // ------------------------------------------------------------------
        // Seed / reset
        // ------------------------------------------------------------------

        public void ResetSampleData()
        {
            using (var connection = Open())
            using (var tx = connection.BeginTransaction())
            {
                // children first because of foreign keys
                Exec(connection, tx, "DELETE FROM SavingsDeposits");
                Exec(connection, tx, "DELETE FROM Transactions");
                Exec(connection, tx, "DELETE FROM Budgets");
                Exec(connection, tx, "DELETE FROM SavingsGoals");
                Exec(connection, tx, "DELETE FROM AllowanceCycles");
                Exec(connection, tx, "DELETE FROM Categories");
                Exec(connection, tx, "DELETE FROM sqlite_sequence"); // restart ids at 1
                tx.Commit();
            }

            SeedDefaultData();

            using (var connection = Open())
                Exec(connection, null, "PRAGMA user_version = 1");
        }

        private void SeedDefaultData()
        {
            string[] presetNames =
            {
                "Food and Canteen",
                "Fare and Transport",
                "School Supplies",
                "Projects and Printing",
                "Load and Data",
                "Tuition and Fees",
                "Rent or Dorm",
                "Entertainment",
                "Savings"
            };

            foreach (string name in presetNames)
                AddCategory(new Category(0, name, true));

            DateTime today = DateTime.Today;
            DateTime cycleStart = today.AddDays(-5);
            DateTime nextAllowance = today.AddDays(9);

            AddCycle(new AllowanceCycle(0, cycleStart, nextAllowance, 3500.00m, 250.00m));

            AddTransaction(new Income(0, cycleStart, 3500.00m, "Allowance", "Bi-weekly school allowance"));
            AddTransaction(new Income(0, today.AddDays(-3), 500.00m, "Part-time job", "Weekend tutoring session"));

            int foodId = GetCategoryIdByName("Food and Canteen");
            int fareId = GetCategoryIdByName("Fare and Transport");
            int printId = GetCategoryIdByName("Projects and Printing");
            int loadId = GetCategoryIdByName("Load and Data");
            int entId = GetCategoryIdByName("Entertainment");
            int suppliesId = GetCategoryIdByName("School Supplies");
            int savingsCatId = GetCategoryIdByName("Savings");

            AddTransaction(new Expense(0, cycleStart, 85.00m, foodId, "Food and Canteen", "Cash", "Need", "Canteen lunch and water"));
            AddTransaction(new Expense(0, cycleStart, 44.00m, fareId, "Fare and Transport", "Cash", "Need", "Jeepney and tricycle fare"));
            AddTransaction(new Expense(0, today.AddDays(-4), 120.00m, printId, "Projects and Printing", "E-wallet", "Need", "OOP chapter documentation printing"));
            AddTransaction(new Expense(0, today.AddDays(-3), 99.00m, loadId, "Load and Data", "E-wallet", "Need", "Weekly mobile data promo"));
            AddTransaction(new Expense(0, today.AddDays(-2), 145.00m, entId, "Entertainment", "E-wallet", "Want", "Milk tea with groupmates"));
            AddTransaction(new Expense(0, today.AddDays(-2), 95.00m, foodId, "Food and Canteen", "Cash", "Need", "Breakfast silog meal"));
            AddTransaction(new Expense(0, today.AddDays(-1), 65.00m, suppliesId, "School Supplies", "Cash", "Need", "Yellow pad and ballpens"));
            AddTransaction(new Expense(0, today.AddDays(-1), 44.00m, fareId, "Fare and Transport", "Cash", "Need", "Roundtrip campus commute"));
            AddTransaction(new Expense(0, today, 110.00m, foodId, "Food and Canteen", "Cash", "Need", "Lunch at student cafeteria"));

            int m = today.Month;
            int y = today.Year;
            SaveOrUpdateBudget(new Budget(0, foodId, "Food and Canteen", m, y, 1800.00m));
            SaveOrUpdateBudget(new Budget(0, fareId, "Fare and Transport", m, y, 800.00m));
            SaveOrUpdateBudget(new Budget(0, printId, "Projects and Printing", m, y, 500.00m));
            SaveOrUpdateBudget(new Budget(0, loadId, "Load and Data", m, y, 400.00m));
            SaveOrUpdateBudget(new Budget(0, entId, "Entertainment", m, y, 300.00m));

            AddSavingsGoal(new SavingsGoal(0, "Capstone Laptop Upgrade Fund", 15000.00m, 2500.00m, today.AddMonths(4)));
            var orgShirtGoal = AddSavingsGoal(new SavingsGoal(0, "CCS Department Org Shirt", 450.00m, 150.00m, today.AddDays(20)));

            var depositTx = AddTransaction(new Expense(0, today.AddDays(-2), 150.00m, savingsCatId, "Savings", "E-wallet", "", "Deposit to: " + orgShirtGoal.GoalName));
            AddSavingsDeposit(new SavingsDeposit(0, orgShirtGoal.GoalId, depositTx.Id, 150.00m, today.AddDays(-2), "Initial deposit"));
        }

        private int GetCategoryIdByName(string name)
        {
            using (var connection = Open())
            {
                object result = Scalar(connection, null,
                    "SELECT CategoryId FROM Categories WHERE Name = @name COLLATE NOCASE LIMIT 1", "@name", name);
                return result == null || result == DBNull.Value ? 1 : Convert.ToInt32(result);
            }
        }

        // ------------------------------------------------------------------
        // Categories
        // ------------------------------------------------------------------

        private const string CategorySelect = "SELECT CategoryId, Name, IsPreset FROM Categories";

        private static Category MapCategory(SqliteDataReader r) =>
            new Category(GetInt(r, 0), r.GetString(1), r.GetInt64(2) != 0);

        public List<Category> GetAllCategories() =>
            Query(CategorySelect + " ORDER BY CategoryId", MapCategory);

        public Category GetCategoryById(int categoryId) =>
            QueryOne(CategorySelect + " WHERE CategoryId = @id", MapCategory, "@id", categoryId);

        private bool CategoryNameExists(string name, int excludeCategoryId)
        {
            using (var connection = Open())
            {
                object count = Scalar(connection, null,
                    "SELECT COUNT(*) FROM Categories WHERE Name = @name COLLATE NOCASE AND CategoryId <> @id",
                    "@name", name, "@id", excludeCategoryId);
                return Convert.ToInt32(count) > 0;
            }
        }

        public Category AddCategory(Category category)
        {
            if (CategoryNameExists(category.Name, 0))
                throw new InvalidOperationException($"A category named '{category.Name}' already exists.");

            int id = InsertAndGetId(
                "INSERT INTO Categories (Name, IsPreset) VALUES (@name, @preset)",
                "@name", category.Name, "@preset", category.IsPreset ? 1 : 0);

            return GetCategoryById(id);
        }

        public void UpdateCategory(Category category)
        {
            if (GetCategoryById(category.CategoryId) == null)
                throw new KeyNotFoundException("Category not found.");

            if (CategoryNameExists(category.Name, category.CategoryId))
                throw new InvalidOperationException($"A category named '{category.Name}' already exists.");

            // Expense / budget category names are read through a JOIN,
            // so renaming here is enough.
            ExecuteNonQuery("UPDATE Categories SET Name = @name WHERE CategoryId = @id",
                "@name", category.Name, "@id", category.CategoryId);
        }

        public void DeleteCategory(int categoryId)
        {
            Category existing = GetCategoryById(categoryId);
            if (existing == null)
                throw new KeyNotFoundException("Category not found.");
            if (existing.IsPreset)
                throw new InvalidOperationException("Preset student categories cannot be deleted.");
            if (CountTransactionsByCategory(categoryId) > 0)
                throw new InvalidOperationException("Cannot delete a category that still has transactions. Move its records to another category first.");

            using (var connection = Open())
            using (var tx = connection.BeginTransaction())
            {
                Exec(connection, tx, "DELETE FROM Budgets WHERE CategoryId = @id", "@id", categoryId);
                Exec(connection, tx, "DELETE FROM Categories WHERE CategoryId = @id", "@id", categoryId);
                tx.Commit();
            }
        }

        public int CountTransactionsByCategory(int categoryId)
        {
            using (var connection = Open())
            {
                object count = Scalar(connection, null,
                    "SELECT COUNT(*) FROM Transactions WHERE CategoryId = @id", "@id", categoryId);
                return Convert.ToInt32(count);
            }
        }

        public void ReassignTransactionCategory(int oldCategoryId, int newCategoryId)
        {
            if (GetCategoryById(newCategoryId) == null)
                throw new KeyNotFoundException("Target category not found.");

            ExecuteNonQuery("UPDATE Transactions SET CategoryId = @new WHERE CategoryId = @old",
                "@new", newCategoryId, "@old", oldCategoryId);
        }

        // ------------------------------------------------------------------
        // Transactions
        // ------------------------------------------------------------------

        private const string TransactionSelect =
            "SELECT t.TransactionId, t.TransactionType, t.Amount, t.TransactionDate, t.CategoryId, c.Name, " +
            "t.Notes, t.Source, t.PaymentMethod, t.ExpenseKind " +
            "FROM Transactions t LEFT JOIN Categories c ON c.CategoryId = t.CategoryId";

        private static Transaction MapTransaction(SqliteDataReader r)
        {
            int id = GetInt(r, 0);
            string type = r.GetString(1);
            decimal amount = GetMoney(r, 2);
            DateTime date = FromDb(r.GetString(3));
            string notes = GetStringOrNull(r, 6);

            if (type == "Income")
                return new Income(id, date, amount, GetStringOrNull(r, 7), notes);

            if (type == "Expense")
                return new Expense(id, date, amount, r.IsDBNull(4) ? 0 : GetInt(r, 4),
                    GetStringOrNull(r, 5), GetStringOrNull(r, 8), GetStringOrNull(r, 9), notes);

            return new Transaction(id, date, amount, notes);
        }

        public List<Transaction> GetAllTransactions() =>
            Query(TransactionSelect + " ORDER BY t.TransactionDate DESC, t.TransactionId DESC", MapTransaction);

        public Transaction GetTransactionById(int transactionId) =>
            QueryOne(TransactionSelect + " WHERE t.TransactionId = @id", MapTransaction, "@id", transactionId);

        private static void ExtractTransactionColumns(Transaction t, out object categoryId, out string source, out string paymentMethod, out string expenseKind)
        {
            categoryId = null;
            source = null;
            paymentMethod = null;
            expenseKind = null;

            if (t is Expense exp)
            {
                categoryId = exp.CategoryId;
                paymentMethod = exp.PaymentMethod;
                expenseKind = exp.ExpenseKind;
            }
            else if (t is Income inc)
            {
                source = inc.Source;
            }
        }

        public Transaction AddTransaction(Transaction transaction)
        {
            ExtractTransactionColumns(transaction, out object categoryId, out string source, out string payment, out string kind);

            int id = InsertAndGetId(
                "INSERT INTO Transactions (TransactionType, Amount, TransactionDate, CategoryId, Notes, Source, PaymentMethod, ExpenseKind) " +
                "VALUES (@type, @amount, @date, @cat, @notes, @source, @payment, @kind)",
                "@type", transaction.TransactionType,
                "@amount", DatabaseHelper.ToCentavos(transaction.Amount),
                "@date", ToDb(transaction.Date),
                "@cat", categoryId,
                "@notes", transaction.Notes,
                "@source", source,
                "@payment", payment,
                "@kind", kind);

            return GetTransactionById(id);
        }

        public void UpdateTransaction(Transaction transaction)
        {
            ExtractTransactionColumns(transaction, out object categoryId, out string source, out string payment, out string kind);

            int rows = ExecuteNonQuery(
                "UPDATE Transactions SET TransactionType = @type, Amount = @amount, TransactionDate = @date, " +
                "CategoryId = @cat, Notes = @notes, Source = @source, PaymentMethod = @payment, ExpenseKind = @kind " +
                "WHERE TransactionId = @id",
                "@type", transaction.TransactionType,
                "@amount", DatabaseHelper.ToCentavos(transaction.Amount),
                "@date", ToDb(transaction.Date),
                "@cat", categoryId,
                "@notes", transaction.Notes,
                "@source", source,
                "@payment", payment,
                "@kind", kind,
                "@id", transaction.Id);

            if (rows == 0)
                throw new KeyNotFoundException("Transaction not found.");
        }

        public void DeleteTransaction(int transactionId)
        {
            ExecuteNonQuery("DELETE FROM Transactions WHERE TransactionId = @id", "@id", transactionId);
        }

        // ------------------------------------------------------------------
        // Budgets
        // ------------------------------------------------------------------

        private const string BudgetSelect =
            "SELECT b.BudgetId, b.CategoryId, c.Name, b.PeriodStart, b.PeriodEnd, b.PeriodType, b.LimitAmount " +
            "FROM Budgets b JOIN Categories c ON c.CategoryId = b.CategoryId";

        private static Budget MapBudget(SqliteDataReader r) =>
            new Budget(GetInt(r, 0), GetInt(r, 1), r.GetString(2), FromDb(r.GetString(3)), FromDb(r.GetString(4)),
                r.GetString(5), GetMoney(r, 6));

        public List<Budget> GetBudgetsForMonth(int month, int year) =>
            Query(BudgetSelect + " WHERE b.Month = @month AND b.Year = @year ORDER BY b.BudgetId", MapBudget,
                "@month", month, "@year", year);

        public Budget GetBudget(int categoryId, int month, int year) =>
            QueryOne(BudgetSelect + " WHERE b.CategoryId = @cat AND b.Month = @month AND b.Year = @year ORDER BY b.BudgetId LIMIT 1",
                MapBudget, "@cat", categoryId, "@month", month, "@year", year);

        public Budget SaveOrUpdateBudget(Budget budget)
        {
            string periodType = budget.PeriodType == "Weekly" ? "Weekly" : "Monthly";
            string start = ToDb(budget.PeriodStart);
            string end = ToDb(budget.PeriodEnd);
            long limit = DatabaseHelper.ToCentavos(budget.LimitAmount);

            int budgetId;
            using (var connection = Open())
            {
                object existing = Scalar(connection, null,
                    "SELECT BudgetId FROM Budgets WHERE CategoryId = @cat AND PeriodType = @type AND PeriodStart = @start AND PeriodEnd = @end",
                    "@cat", budget.CategoryId, "@type", periodType, "@start", start, "@end", end);

                if (existing != null && existing != DBNull.Value)
                {
                    budgetId = Convert.ToInt32(existing);
                    Exec(connection, null, "UPDATE Budgets SET LimitAmount = @limit WHERE BudgetId = @id",
                        "@limit", limit, "@id", budgetId);
                }
                else
                {
                    Exec(connection, null,
                        "INSERT INTO Budgets (CategoryId, Month, Year, PeriodType, PeriodStart, PeriodEnd, LimitAmount) " +
                        "VALUES (@cat, @month, @year, @type, @start, @end, @limit)",
                        "@cat", budget.CategoryId,
                        "@month", budget.PeriodStart.Month,
                        "@year", budget.PeriodStart.Year,
                        "@type", periodType,
                        "@start", start,
                        "@end", end,
                        "@limit", limit);
                    budgetId = Convert.ToInt32(Scalar(connection, null, "SELECT last_insert_rowid()"));
                }
            }

            return QueryOne(BudgetSelect + " WHERE b.BudgetId = @id", MapBudget, "@id", budgetId);
        }

        public void DeleteBudget(int budgetId)
        {
            ExecuteNonQuery("DELETE FROM Budgets WHERE BudgetId = @id", "@id", budgetId);
        }

        // ------------------------------------------------------------------
        // Allowance cycles
        // ------------------------------------------------------------------

        private const string CycleSelect = "SELECT CycleId, StartDate, EndDate, AllowanceAmount, CarryOver FROM AllowanceCycles";

        private static AllowanceCycle MapCycle(SqliteDataReader r) =>
            new AllowanceCycle(GetInt(r, 0), FromDb(r.GetString(1)), FromDb(r.GetString(2)), GetMoney(r, 3), GetMoney(r, 4));

        public List<AllowanceCycle> GetAllCycles() =>
            Query(CycleSelect + " ORDER BY CycleId", MapCycle);

        public AllowanceCycle GetCurrentCycle() =>
            QueryOne(CycleSelect + " ORDER BY CycleId DESC LIMIT 1", MapCycle);

        public AllowanceCycle AddCycle(AllowanceCycle cycle)
        {
            int id = InsertAndGetId(
                "INSERT INTO AllowanceCycles (StartDate, EndDate, AllowanceAmount, CarryOver) VALUES (@start, @end, @amount, @carry)",
                "@start", ToDb(cycle.StartDate),
                "@end", ToDb(cycle.EndDate),
                "@amount", DatabaseHelper.ToCentavos(cycle.AllowanceAmount),
                "@carry", DatabaseHelper.ToCentavos(cycle.CarryOver));

            return QueryOne(CycleSelect + " WHERE CycleId = @id", MapCycle, "@id", id);
        }

        public void UpdateCycle(AllowanceCycle cycle)
        {
            int rows = ExecuteNonQuery(
                "UPDATE AllowanceCycles SET StartDate = @start, EndDate = @end, AllowanceAmount = @amount, CarryOver = @carry WHERE CycleId = @id",
                "@start", ToDb(cycle.StartDate),
                "@end", ToDb(cycle.EndDate),
                "@amount", DatabaseHelper.ToCentavos(cycle.AllowanceAmount),
                "@carry", DatabaseHelper.ToCentavos(cycle.CarryOver),
                "@id", cycle.CycleId);

            if (rows == 0)
                throw new KeyNotFoundException("Allowance cycle not found.");
        }

        // ------------------------------------------------------------------
        // Savings goals
        // ------------------------------------------------------------------

        private const string GoalSelect = "SELECT GoalId, GoalName, TargetAmount, SavedAmount, TargetDate FROM SavingsGoals";

        private static SavingsGoal MapGoal(SqliteDataReader r) =>
            new SavingsGoal(GetInt(r, 0), r.GetString(1), GetMoney(r, 2), GetMoney(r, 3),
                r.IsDBNull(4) ? (DateTime?)null : FromDb(r.GetString(4)));

        public List<SavingsGoal> GetAllSavingsGoals() =>
            Query(GoalSelect + " ORDER BY GoalId", MapGoal);

        public SavingsGoal GetSavingsGoalById(int goalId) =>
            QueryOne(GoalSelect + " WHERE GoalId = @id", MapGoal, "@id", goalId);

        public SavingsGoal AddSavingsGoal(SavingsGoal goal)
        {
            int id = InsertAndGetId(
                "INSERT INTO SavingsGoals (GoalName, TargetAmount, SavedAmount, TargetDate) VALUES (@name, @target, @saved, @date)",
                "@name", goal.GoalName,
                "@target", DatabaseHelper.ToCentavos(goal.TargetAmount),
                "@saved", DatabaseHelper.ToCentavos(goal.SavedAmount),
                "@date", goal.TargetDate.HasValue ? ToDb(goal.TargetDate.Value) : null);

            return GetSavingsGoalById(id);
        }

        public void UpdateSavingsGoal(SavingsGoal goal)
        {
            int rows = ExecuteNonQuery(
                "UPDATE SavingsGoals SET GoalName = @name, TargetAmount = @target, SavedAmount = @saved, TargetDate = @date WHERE GoalId = @id",
                "@name", goal.GoalName,
                "@target", DatabaseHelper.ToCentavos(goal.TargetAmount),
                "@saved", DatabaseHelper.ToCentavos(goal.SavedAmount),
                "@date", goal.TargetDate.HasValue ? ToDb(goal.TargetDate.Value) : null,
                "@id", goal.GoalId);

            if (rows == 0)
                throw new KeyNotFoundException("Savings goal not found.");
        }

        public void DeleteSavingsGoal(int goalId)
        {
            // Same behavior as the in-memory store: deleting a goal also removes
            // its deposits and the expense transactions linked to those deposits.
            using (var connection = Open())
            using (var tx = connection.BeginTransaction())
            {
                var linkedTransactionIds = new List<long>();
                using (var cmd = CreateCommand(connection, tx,
                    "SELECT TransactionId FROM SavingsDeposits WHERE GoalId = @id", new object[] { "@id", goalId }))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                        linkedTransactionIds.Add(reader.GetInt64(0));
                }

                Exec(connection, tx, "DELETE FROM SavingsDeposits WHERE GoalId = @id", "@id", goalId);

                foreach (long transactionId in linkedTransactionIds)
                    Exec(connection, tx, "DELETE FROM Transactions WHERE TransactionId = @id", "@id", transactionId);

                Exec(connection, tx, "DELETE FROM SavingsGoals WHERE GoalId = @id", "@id", goalId);
                tx.Commit();
            }
        }

        // ------------------------------------------------------------------
        // Savings deposits
        // ------------------------------------------------------------------

        private const string DepositSelect =
            "SELECT DepositId, GoalId, TransactionId, Amount, DepositDate, Notes, IsExtraAllowance FROM SavingsDeposits";

        private static SavingsDeposit MapDeposit(SqliteDataReader r) =>
            new SavingsDeposit(GetInt(r, 0), GetInt(r, 1), GetInt(r, 2), GetMoney(r, 3), FromDb(r.GetString(4)),
                GetStringOrNull(r, 5), r.GetInt64(6) != 0);

        public List<SavingsDeposit> GetDepositsForGoal(int goalId) =>
            Query(DepositSelect + " WHERE GoalId = @id ORDER BY DepositDate DESC, DepositId DESC", MapDeposit, "@id", goalId);

        public SavingsDeposit GetDepositByTransactionId(int transactionId) =>
            QueryOne(DepositSelect + " WHERE TransactionId = @id LIMIT 1", MapDeposit, "@id", transactionId);

        public SavingsDeposit AddSavingsDeposit(SavingsDeposit deposit)
        {
            int id = InsertAndGetId(
                "INSERT INTO SavingsDeposits (GoalId, TransactionId, Amount, DepositDate, IsExtraAllowance, Notes) " +
                "VALUES (@goal, @tx, @amount, @date, @extra, @notes)",
                "@goal", deposit.GoalId,
                "@tx", deposit.TransactionId,
                "@amount", DatabaseHelper.ToCentavos(deposit.Amount),
                "@date", ToDb(deposit.Date),
                "@extra", deposit.IsExtraAllowance ? 1 : 0,
                "@notes", deposit.Notes ?? string.Empty);

            return QueryOne(DepositSelect + " WHERE DepositId = @id", MapDeposit, "@id", id);
        }

        public void DeleteSavingsDeposit(int depositId)
        {
            ExecuteNonQuery("DELETE FROM SavingsDeposits WHERE DepositId = @id", "@id", depositId);
        }
    }
}
