// SQL Server implementation of IStore using System.Data.SqlClient (ships with .NET Framework 3.5 SP1).
// Every statement is parameterised; identifiers come only from entity metadata and are always bracketed.
// Target: SQL Server 2008 R2 (no features newer than that are used).
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace PropertyInsurance.Core
{
    public sealed class SqlStore : IStore
    {
        private readonly string connectionString;
        private readonly string dataSource;
        private readonly string database;
        private SqlConnection txConnection;
        private SqlTransaction tx;

        public SqlStore(string connectionString)
        {
            if (Text.IsBlank(connectionString)) throw new DatastoreException("No database connection string is configured");
            this.connectionString = connectionString;
            try
            {
                SqlConnectionStringBuilder b = new SqlConnectionStringBuilder(connectionString);
                dataSource = b.DataSource;
                database = b.InitialCatalog;
            }
            catch (ArgumentException ex)
            {
                throw new DatastoreException("The database connection string is not valid: " + ex.Message, ex);
            }
        }

        public string DataSource { get { return dataSource; } }
        public string DatabaseName { get { return database; } }
        public string Describe() { return "SQL Server " + dataSource + " / " + database; }

        public bool IsReachable(out string problem)
        {
            problem = null;
            try
            {
                using (SqlConnection c = new SqlConnection(connectionString))
                {
                    c.Open();
                    using (SqlCommand cmd = new SqlCommand("SELECT 1", c)) { cmd.ExecuteScalar(); }
                }
                return true;
            }
            catch (SqlException ex)
            {
                problem = "Cannot reach " + dataSource + ": " + ex.Message;
                return false;
            }
        }

        // ---- connection plumbing -------------------------------------------------------------------------

        private SqlConnection Open(out bool owned)
        {
            if (txConnection != null)
            {
                owned = false;
                return txConnection;
            }
            owned = true;
            try
            {
                SqlConnection c = new SqlConnection(connectionString);
                c.Open();
                return c;
            }
            catch (SqlException ex)
            {
                throw new DatastoreException("The database is not available: " + ex.Message, ex);
            }
        }

        private SqlCommand Command(SqlConnection c, string sql)
        {
            SqlCommand cmd = new SqlCommand(sql, c);
            cmd.CommandTimeout = 30;
            if (tx != null) cmd.Transaction = tx;
            return cmd;
        }

        private static void AddParam(SqlCommand cmd, string name, object value, PropertyInfo p)
        {
            SqlParameter prm = new SqlParameter();
            prm.ParameterName = name;
            Type t = p == null ? (value == null ? typeof(string) : value.GetType()) : p.PropertyType;
            Type inner = Nullable.GetUnderlyingType(t) ?? t;
            if (inner == typeof(decimal))
            {
                prm.SqlDbType = SqlDbType.Decimal;
                prm.Precision = 14;
                prm.Scale = p == null ? (byte)4 : (byte)EntityMap.Scale(p);
            }
            else if (inner == typeof(DateTime)) prm.SqlDbType = SqlDbType.DateTime;
            else if (inner == typeof(int)) prm.SqlDbType = SqlDbType.Int;
            else if (inner == typeof(bool)) prm.SqlDbType = SqlDbType.Bit;
            else
            {
                prm.SqlDbType = SqlDbType.NVarChar;
                prm.Size = p == null ? 4000 : EntityMap.MaxLength(p);
            }
            prm.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(prm);
        }

        private static DatastoreException Translate(SqlException ex)
        {
            switch (ex.Number)
            {
                case 2627:
                case 2601: return new DatastoreException("Duplicate value violates a unique constraint: " + ex.Message, ex);
                case 547: return new DatastoreException("Constraint violation (foreign key or check): " + ex.Message, ex);
                case 515: return new DatastoreException("A required value is missing: " + ex.Message, ex);
                case 8152:
                case 2628: return new DatastoreException("A value is too long for its column: " + ex.Message, ex);
                case 1205: return new DatastoreException("The database rolled back this request (deadlock); try again", ex);
                default: return new DatastoreException("Database error " + ex.Number + ": " + ex.Message, ex);
            }
        }

        private T Run<T>(Func<SqlConnection, T> work)
        {
            bool owned;
            SqlConnection c = Open(out owned);
            try
            {
                return work(c);
            }
            catch (SqlException ex)
            {
                throw Translate(ex);
            }
            finally
            {
                if (owned) c.Dispose();
            }
        }

        // ---- statement building --------------------------------------------------------------------------

        private static string Q(string identifier) { return "[" + identifier + "]"; }

        private static string ColumnList(EntityMap map, bool includeKeys)
        {
            StringBuilder sb = new StringBuilder();
            foreach (PropertyInfo p in map.Columns)
            {
                if (!includeKeys && (p.Name == "Id" || p.Name == "Version")) continue;
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(Q(p.Name));
            }
            return sb.ToString();
        }

        private static string Where(EntityMap map, Query query, SqlCommand cmd)
        {
            StringBuilder sb = new StringBuilder();
            int n = 0;
            foreach (Criterion c in query.Criteria)
            {
                PropertyInfo p = map.Column(c.Column);
                sb.Append(sb.Length == 0 ? " WHERE " : " AND ");
                string col = Q(c.Column);
                string name = "@q" + n++;
                switch (c.Op)
                {
                    case Op.Eq: sb.Append(col + " = " + name); AddParam(cmd, name, c.Value, p); break;
                    case Op.Ne: sb.Append(col + " <> " + name); AddParam(cmd, name, c.Value, p); break;
                    case Op.Gt: sb.Append(col + " > " + name); AddParam(cmd, name, c.Value, p); break;
                    case Op.Ge: sb.Append(col + " >= " + name); AddParam(cmd, name, c.Value, p); break;
                    case Op.Lt: sb.Append(col + " < " + name); AddParam(cmd, name, c.Value, p); break;
                    case Op.Le: sb.Append(col + " <= " + name); AddParam(cmd, name, c.Value, p); break;
                    case Op.Like:
                        sb.Append(col + " LIKE " + name + " ESCAPE '\\'");
                        SqlParameter lp = new SqlParameter(name, SqlDbType.NVarChar, 400);
                        lp.Value = "%" + Text.EscapeLike(Convert.ToString(c.Value)) + "%";
                        cmd.Parameters.Add(lp);
                        break;
                    case Op.In:
                        List<object> values = (List<object>)c.Value;
                        if (values.Count == 0) { sb.Append("1 = 0"); break; }
                        sb.Append(col + " IN (");
                        for (int i = 0; i < values.Count; i++)
                        {
                            string item = name + "_" + i;
                            if (i > 0) sb.Append(", ");
                            sb.Append(item);
                            AddParam(cmd, item, values[i], p);
                        }
                        sb.Append(")");
                        break;
                    case Op.IsNull: sb.Append(col + " IS NULL"); break;
                    case Op.NotNull: sb.Append(col + " IS NOT NULL"); break;
                }
            }
            return sb.ToString();
        }

        private static object Read(object raw, PropertyInfo p)
        {
            if (raw == DBNull.Value) return null;
            Type t = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            if (t == typeof(decimal)) return Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
            return raw;
        }

        private static T Materialise<T>(EntityMap map, SqlDataReader r) where T : Entity, new()
        {
            T e = new T();
            foreach (PropertyInfo p in map.Columns)
            {
                p.SetValue(e, Read(r[p.Name], p), null);
            }
            return e;
        }

        // ---- IStore ----------------------------------------------------------------------------------------

        public T Get<T>(int id) where T : Entity, new()
        {
            List<T> rows = Find<T>(new Query().Eq("Id", id));
            return rows.Count == 0 ? null : rows[0];
        }

        public int Insert<T>(T entity) where T : Entity, new()
        {
            EntityMap map = EntityMap.For<T>();
            StringBuilder names = new StringBuilder();
            StringBuilder values = new StringBuilder();
            List<PropertyInfo> used = new List<PropertyInfo>();
            foreach (PropertyInfo p in map.Columns)
            {
                if (p.Name == "Id" || p.Name == "Version") continue;
                if (used.Count > 0) { names.Append(", "); values.Append(", "); }
                names.Append(Q(p.Name));
                values.Append("@p" + used.Count);
                used.Add(p);
            }
            string sql = "INSERT INTO " + Q(map.Table) + " ([Version], " + names + ") VALUES (1, " + values + "); SELECT CAST(SCOPE_IDENTITY() AS int);";
            int id = Run<int>(delegate(SqlConnection c)
            {
                using (SqlCommand cmd = Command(c, sql))
                {
                    for (int i = 0; i < used.Count; i++) AddParam(cmd, "@p" + i, used[i].GetValue(entity, null), used[i]);
                    return (int)cmd.ExecuteScalar();
                }
            });
            entity.Id = id;
            entity.Version = 1;
            return id;
        }

        public void Update<T>(T entity) where T : Entity, new()
        {
            EntityMap map = EntityMap.For<T>();
            StringBuilder set = new StringBuilder();
            List<PropertyInfo> used = new List<PropertyInfo>();
            foreach (PropertyInfo p in map.Columns)
            {
                if (p.Name == "Id" || p.Name == "Version") continue;
                if (used.Count > 0) set.Append(", ");
                set.Append(Q(p.Name) + " = @p" + used.Count);
                used.Add(p);
            }
            string sql = "UPDATE " + Q(map.Table) + " SET [Version] = [Version] + 1, " + set + " WHERE [Id] = @id AND [Version] = @ver";
            int rows = Run<int>(delegate(SqlConnection c)
            {
                using (SqlCommand cmd = Command(c, sql))
                {
                    for (int i = 0; i < used.Count; i++) AddParam(cmd, "@p" + i, used[i].GetValue(entity, null), used[i]);
                    cmd.Parameters.Add(new SqlParameter("@id", entity.Id));
                    cmd.Parameters.Add(new SqlParameter("@ver", entity.Version));
                    return cmd.ExecuteNonQuery();
                }
            });
            if (rows == 0)
            {
                throw new ConcurrencyException(map.Table + " " + entity.Id + " was changed or removed by another user");
            }
            entity.Version++;
        }

        public void Delete<T>(int id) where T : Entity, new()
        {
            EntityMap map = EntityMap.For<T>();
            Run<int>(delegate(SqlConnection c)
            {
                using (SqlCommand cmd = Command(c, "DELETE FROM " + Q(map.Table) + " WHERE [Id] = @id"))
                {
                    cmd.Parameters.Add(new SqlParameter("@id", id));
                    return cmd.ExecuteNonQuery();
                }
            });
        }

        public List<T> Find<T>(Query query) where T : Entity, new()
        {
            EntityMap map = EntityMap.For<T>();
            return Run<List<T>>(delegate(SqlConnection c)
            {
                using (SqlCommand cmd = Command(c, string.Empty))
                {
                    StringBuilder sql = new StringBuilder("SELECT ");
                    if (query.Limit > 0) sql.Append("TOP (" + query.Limit.ToString(CultureInfo.InvariantCulture) + ") ");
                    sql.Append(ColumnList(map, true) + " FROM " + Q(map.Table));
                    sql.Append(Where(map, query, cmd));
                    if (query.Ordering.Count > 0)
                    {
                        sql.Append(" ORDER BY ");
                        bool first = true;
                        foreach (KeyValuePair<string, bool> o in query.Ordering)
                        {
                            map.Column(o.Key);
                            if (!first) sql.Append(", ");
                            sql.Append(Q(o.Key) + (o.Value ? " DESC" : " ASC"));
                            first = false;
                        }
                        sql.Append(", [Id] ASC");
                    }
                    else
                    {
                        sql.Append(" ORDER BY [Id] ASC");
                    }
                    cmd.CommandText = sql.ToString();
                    List<T> result = new List<T>();
                    using (SqlDataReader r = cmd.ExecuteReader())
                    {
                        while (r.Read()) result.Add(Materialise<T>(map, r));
                    }
                    return result;
                }
            });
        }

        public int Count<T>(Query query) where T : Entity, new()
        {
            EntityMap map = EntityMap.For<T>();
            return Run<int>(delegate(SqlConnection c)
            {
                using (SqlCommand cmd = Command(c, string.Empty))
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM " + Q(map.Table) + Where(map, query, cmd);
                    return (int)cmd.ExecuteScalar();
                }
            });
        }

        public decimal Sum<T>(string column, Query query) where T : Entity, new()
        {
            EntityMap map = EntityMap.For<T>();
            map.Column(column);
            return Run<decimal>(delegate(SqlConnection c)
            {
                using (SqlCommand cmd = Command(c, string.Empty))
                {
                    cmd.CommandText = "SELECT COALESCE(SUM(" + Q(column) + "), 0) FROM " + Q(map.Table) + Where(map, query, cmd);
                    return Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
            });
        }

        public void InTransaction(Action<IStore> work)
        {
            if (tx != null)
            {
                work(this);
                return;
            }
            try
            {
                txConnection = new SqlConnection(connectionString);
                txConnection.Open();
            }
            catch (SqlException ex)
            {
                if (txConnection != null) txConnection.Dispose();
                txConnection = null;
                throw new DatastoreException("The database is not available: " + ex.Message, ex);
            }
            tx = txConnection.BeginTransaction(IsolationLevel.ReadCommitted);
            try
            {
                work(this);
                tx.Commit();
            }
            catch
            {
                try { tx.Rollback(); }
                catch (InvalidOperationException) { /* already rolled back by the server */ }
                throw;
            }
            finally
            {
                tx.Dispose();
                tx = null;
                txConnection.Dispose();
                txConnection = null;
            }
        }

        public int DeleteAll(Type entityType)
        {
            string table = Q(EntityMap.For(entityType).Table);
            return Run<int>(delegate(SqlConnection c)
            {
                using (SqlCommand cmd = Command(c, "DELETE FROM " + table)) { return cmd.ExecuteNonQuery(); }
            });
        }

        // ---- scripts and procedures ------------------------------------------------------------------------

        /// <summary>Runs a batch of T-SQL statements (schema, no parameters). Used only by the guarded demo tooling.</summary>
        public void ExecuteScript(string sql)
        {
            Run<int>(delegate(SqlConnection c)
            {
                using (SqlCommand cmd = Command(c, sql)) { return cmd.ExecuteNonQuery(); }
            });
        }

        public int TableCount()
        {
            return Run<int>(delegate(SqlConnection c)
            {
                using (SqlCommand cmd = Command(c, "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_TYPE = 'BASE TABLE'"))
                {
                    return (int)cmd.ExecuteScalar();
                }
            });
        }

        /// <summary>Calls dbo.usp_TableCounts (sql/procedures.sql) and returns table name to row count.</summary>
        public Dictionary<string, int> ProcedureTableCounts()
        {
            return Run<Dictionary<string, int>>(delegate(SqlConnection c)
            {
                Dictionary<string, int> result = new Dictionary<string, int>();
                using (SqlCommand cmd = Command(c, "dbo.usp_TableCounts"))
                {
                    cmd.CommandType = CommandType.StoredProcedure;
                    using (SqlDataReader r = cmd.ExecuteReader())
                    {
                        while (r.Read()) result[r.GetString(0)] = r.GetInt32(1);
                    }
                }
                return result;
            });
        }

        /// <summary>Calls dbo.usp_AgingBuckets (sql/procedures.sql): open invoice balance by days past due.</summary>
        public List<KeyValuePair<string, decimal>> ProcedureAgingBuckets(DateTime asOf)
        {
            return Run<List<KeyValuePair<string, decimal>>>(delegate(SqlConnection c)
            {
                List<KeyValuePair<string, decimal>> result = new List<KeyValuePair<string, decimal>>();
                using (SqlCommand cmd = Command(c, "dbo.usp_AgingBuckets"))
                {
                    cmd.CommandType = CommandType.StoredProcedure;
                    SqlParameter p = new SqlParameter("@AsOf", SqlDbType.DateTime);
                    p.Value = asOf;
                    cmd.Parameters.Add(p);
                    using (SqlDataReader r = cmd.ExecuteReader())
                    {
                        while (r.Read()) result.Add(new KeyValuePair<string, decimal>(r.GetString(0), r.GetDecimal(1)));
                    }
                }
                return result;
            });
        }
    }
}
