// Persistence abstraction: entity metadata attributes, a small query object, and the IStore contract.
// The same service code runs against SqlStore (SQL Server) and MemoryStore (tests only).
using System;
using System.Collections.Generic;
using System.Reflection;

namespace PropertyInsurance.Core
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class TableAttribute : Attribute
    {
        private readonly string name;
        public TableAttribute(string name) { this.name = name; }
        public string Name { get { return name; } }
    }

    /// <summary>Marks a property as part of a unique constraint (optionally a named composite group).</summary>
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public sealed class UniqueAttribute : Attribute
    {
        private readonly string group;
        public UniqueAttribute() { group = null; }
        public UniqueAttribute(string group) { this.group = group; }
        public string Group { get { return group; } }
    }

    [AttributeUsage(AttributeTargets.Property)]
    public sealed class MaxLengthAttribute : Attribute
    {
        private readonly int length;
        public MaxLengthAttribute(int length) { this.length = length; }
        public int Length { get { return length; } }
    }

    /// <summary>Decimal column with a custom scale (default is decimal(14,2)).</summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class ScaleAttribute : Attribute
    {
        private readonly int scale;
        public ScaleAttribute(int scale) { this.scale = scale; }
        public int Value { get { return scale; } }
    }

    [AttributeUsage(AttributeTargets.Property)]
    public sealed class NullableColumnAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Property)]
    public sealed class NotMappedAttribute : Attribute { }

    /// <summary>Indexed lookup column, used by the schema generator.</summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class IndexedAttribute : Attribute { }

    public abstract class Entity
    {
        public int Id { get; set; }
        /// <summary>Optimistic concurrency counter, incremented by every update.</summary>
        public int Version { get; set; }
    }

    public enum Op { Eq, Ne, Gt, Ge, Lt, Le, Like, In, IsNull, NotNull }

    public sealed class Criterion
    {
        public string Column;
        public Op Op;
        public object Value;
    }

    /// <summary>Fluent filter, ordering and limit description. Columns are validated against entity metadata.</summary>
    public sealed class Query
    {
        private readonly List<Criterion> where = new List<Criterion>();
        private readonly List<KeyValuePair<string, bool>> order = new List<KeyValuePair<string, bool>>();
        private int limit;

        public static Query All() { return new Query(); }
        public IList<Criterion> Criteria { get { return where; } }
        public IList<KeyValuePair<string, bool>> Ordering { get { return order; } }
        public int Limit { get { return limit; } }

        private Query Add(string col, Op op, object value)
        {
            Criterion c = new Criterion();
            c.Column = col; c.Op = op; c.Value = value;
            where.Add(c);
            return this;
        }

        public Query Eq(string col, object v) { return Add(col, Op.Eq, v); }
        public Query Ne(string col, object v) { return Add(col, Op.Ne, v); }
        public Query Gt(string col, object v) { return Add(col, Op.Gt, v); }
        public Query Ge(string col, object v) { return Add(col, Op.Ge, v); }
        public Query Lt(string col, object v) { return Add(col, Op.Lt, v); }
        public Query Le(string col, object v) { return Add(col, Op.Le, v); }
        public Query Contains(string col, string text) { return Add(col, Op.Like, text); }
        public Query In(string col, IEnumerable<object> values) { return Add(col, Op.In, new List<object>(values)); }
        public Query IsNull(string col) { return Add(col, Op.IsNull, null); }
        public Query NotNull(string col) { return Add(col, Op.NotNull, null); }
        public Query Asc(string col) { order.Add(new KeyValuePair<string, bool>(col, false)); return this; }
        public Query Desc(string col) { order.Add(new KeyValuePair<string, bool>(col, true)); return this; }
        public Query Take(int n) { limit = n; return this; }
    }

    /// <summary>Reflection metadata for one entity type, cached per type.</summary>
    public sealed class EntityMap
    {
        private static readonly Dictionary<Type, EntityMap> cache = new Dictionary<Type, EntityMap>();
        private readonly List<PropertyInfo> columns = new List<PropertyInfo>();

        public Type EntityType { get; private set; }
        public string Table { get; private set; }
        public IList<PropertyInfo> Columns { get { return columns; } }

        public static EntityMap For(Type t)
        {
            lock (cache)
            {
                EntityMap map;
                if (!cache.TryGetValue(t, out map))
                {
                    map = new EntityMap(t);
                    cache[t] = map;
                }
                return map;
            }
        }

        public static EntityMap For<T>() { return For(typeof(T)); }

        private EntityMap(Type t)
        {
            EntityType = t;
            object[] attrs = t.GetCustomAttributes(typeof(TableAttribute), false);
            if (attrs.Length == 0) throw new InvalidOperationException(t.Name + " has no [Table] attribute");
            Table = ((TableAttribute)attrs[0]).Name;
            foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (p.GetCustomAttributes(typeof(NotMappedAttribute), false).Length > 0) continue;
                if (!p.CanRead || !p.CanWrite) continue;
                columns.Add(p);
            }
        }

        public PropertyInfo Column(string name)
        {
            foreach (PropertyInfo p in columns)
            {
                if (p.Name == name) return p;
            }
            throw new ArgumentException("Unknown column " + name + " on " + Table);
        }

        public static bool IsNullable(PropertyInfo p)
        {
            if (p.GetCustomAttributes(typeof(NullableColumnAttribute), false).Length > 0) return true;
            return p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(Nullable<>);
        }

        public static int MaxLength(PropertyInfo p)
        {
            object[] a = p.GetCustomAttributes(typeof(MaxLengthAttribute), false);
            return a.Length == 0 ? 100 : ((MaxLengthAttribute)a[0]).Length;
        }

        public static int Scale(PropertyInfo p)
        {
            object[] a = p.GetCustomAttributes(typeof(ScaleAttribute), false);
            return a.Length == 0 ? 2 : ((ScaleAttribute)a[0]).Value;
        }
    }

    /// <summary>The persistence contract used by every service. Implementations must be thread-compatible per instance.</summary>
    public interface IStore
    {
        T Get<T>(int id) where T : Entity, new();
        int Insert<T>(T entity) where T : Entity, new();
        /// <summary>Updates by Id and Version; throws ConcurrencyException when the stored Version differs.</summary>
        void Update<T>(T entity) where T : Entity, new();
        void Delete<T>(int id) where T : Entity, new();
        List<T> Find<T>(Query query) where T : Entity, new();
        int Count<T>(Query query) where T : Entity, new();
        decimal Sum<T>(string column, Query query) where T : Entity, new();
        /// <summary>Runs work atomically; any exception rolls back every change made inside. Nested calls join the outer unit.</summary>
        void InTransaction(Action<IStore> work);
        /// <summary>Server and database description without credentials, for the status panel and the demo guard.</summary>
        string Describe();
        string DataSource { get; }
        /// <summary>Database (catalog) name; checked by the demo guard before any seed or reset.</summary>
        string DatabaseName { get; }
        bool IsReachable(out string problem);
        /// <summary>Deletes every row of one entity table (used only by the guarded reset tool); returns the number of rows removed.</summary>
        int DeleteAll(Type entityType);
    }

    public static class StoreExtensions
    {
        public static T Require<T>(this IStore store, int id) where T : Entity, new()
        {
            T item = store.Get<T>(id);
            if (item == null) throw new BusinessRuleException(typeof(T).Name + " " + id + " was not found");
            return item;
        }

        public static T First<T>(this IStore store, Query q) where T : Entity, new()
        {
            List<T> rows = store.Find<T>(q.Take(1));
            return rows.Count == 0 ? null : rows[0];
        }

        public static bool Exists<T>(this IStore store, Query q) where T : Entity, new()
        {
            return store.Count<T>(q) > 0;
        }

        /// <summary>Returns the transaction result of work, for callers that need a value back.</summary>
        public static T InTransaction<T>(this IStore store, Func<IStore, T> work)
        {
            T result = default(T);
            store.InTransaction(delegate(IStore s) { result = work(s); });
            return result;
        }
    }
}
