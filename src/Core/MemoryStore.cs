// In-memory IStore used by the automated tests and by tooling that must run without SQL Server.
// It is a SIMULATION of the relational store: it enforces the same declared constraints (NOT NULL, length,
// UNIQUE, FOREIGN KEY, optimistic version) so service tests see database-like failures, but it is not a database.
using System;
using System.Collections.Generic;
using System.Reflection;

namespace PropertyInsurance.Core
{
    public static class ValueCompare
    {
        public static int Compare(object a, object b)
        {
            if (a == null && b == null) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            if (a is string || b is string)
            {
                return string.Compare(a.ToString(), b.ToString(), StringComparison.OrdinalIgnoreCase);
            }
            if (a is bool) return ((bool)a).CompareTo(Convert.ToBoolean(b));
            if (a is DateTime) return ((DateTime)a).CompareTo(Convert.ToDateTime(b));
            return Convert.ToDecimal(a).CompareTo(Convert.ToDecimal(b));
        }

        public static bool Matches(object actual, Criterion c)
        {
            switch (c.Op)
            {
                case Op.Eq: return Compare(actual, c.Value) == 0;
                case Op.Ne: return Compare(actual, c.Value) != 0;
                case Op.Gt: return actual != null && Compare(actual, c.Value) > 0;
                case Op.Ge: return actual != null && Compare(actual, c.Value) >= 0;
                case Op.Lt: return actual != null && Compare(actual, c.Value) < 0;
                case Op.Le: return actual != null && Compare(actual, c.Value) <= 0;
                case Op.Like:
                    return actual != null && actual.ToString().IndexOf(Convert.ToString(c.Value), StringComparison.OrdinalIgnoreCase) >= 0;
                case Op.In:
                    foreach (object v in (List<object>)c.Value)
                    {
                        if (Compare(actual, v) == 0) return true;
                    }
                    return false;
                case Op.IsNull: return actual == null;
                case Op.NotNull: return actual != null;
            }
            return false;
        }
    }

    public sealed class MemoryStore : IStore
    {
        private static readonly DateTime MinDate = new DateTime(1753, 1, 1);
        private readonly Dictionary<Type, SortedDictionary<int, Entity>> tables = new Dictionary<Type, SortedDictionary<int, Entity>>();
        private readonly Dictionary<Type, int> lastId = new Dictionary<Type, int>();
        private List<Action> undo;
        private int depth;

        /// <summary>Test hook: called before every write with the operation name and entity type; throw to simulate a failure.</summary>
        public Action<string, Type> BeforeWrite;

        public string DataSource { get { return "memory"; } }
        /// <summary>Settable so tests can exercise the demo guard's name check.</summary>
        public string DatabaseName { get; set; }
        public string Describe() { return "In-memory test store (simulation, not a database)"; }

        public int DeleteAll(Type entityType)
        {
            if (BeforeWrite != null) BeforeWrite("DeleteAll", entityType);
            SortedDictionary<int, Entity> table = Table(entityType);
            int n = table.Count;
            Dictionary<int, Entity> saved = new Dictionary<int, Entity>(table);
            table.Clear();
            Log(delegate { foreach (KeyValuePair<int, Entity> kv in saved) table[kv.Key] = kv.Value; });
            return n;
        }

        public bool IsReachable(out string problem)
        {
            problem = null;
            return true;
        }

        private SortedDictionary<int, Entity> Table(Type t)
        {
            SortedDictionary<int, Entity> table;
            if (!tables.TryGetValue(t, out table))
            {
                table = new SortedDictionary<int, Entity>();
                tables[t] = table;
            }
            return table;
        }

        private static T Clone<T>(Entity source) where T : Entity, new()
        {
            return (T)CloneEntity(source);
        }

        private static Entity CloneEntity(Entity source)
        {
            Entity copy = (Entity)Activator.CreateInstance(source.GetType());
            foreach (PropertyInfo p in EntityMap.For(source.GetType()).Columns)
            {
                p.SetValue(copy, p.GetValue(source, null), null);
            }
            return copy;
        }

        private void Log(Action inverse)
        {
            if (undo != null) undo.Add(inverse);
        }

        public T Get<T>(int id) where T : Entity, new()
        {
            Entity e;
            return Table(typeof(T)).TryGetValue(id, out e) ? Clone<T>(e) : null;
        }

        public int Insert<T>(T entity) where T : Entity, new()
        {
            if (BeforeWrite != null) BeforeWrite("Insert", typeof(T));
            Check(entity, true);
            int id;
            lastId.TryGetValue(typeof(T), out id);
            id++;
            lastId[typeof(T)] = id;
            Entity stored = CloneEntity(entity);
            stored.Id = id;
            stored.Version = 1;
            Table(typeof(T))[id] = stored;
            entity.Id = id;
            entity.Version = 1;
            Type type = typeof(T);
            Log(delegate { Table(type).Remove(id); });
            return id;
        }

        public void Update<T>(T entity) where T : Entity, new()
        {
            if (BeforeWrite != null) BeforeWrite("Update", typeof(T));
            Entity current;
            if (!Table(typeof(T)).TryGetValue(entity.Id, out current))
            {
                throw new ConcurrencyException(typeof(T).Name + " " + entity.Id + " no longer exists");
            }
            if (current.Version != entity.Version)
            {
                throw new ConcurrencyException(typeof(T).Name + " " + entity.Id + " was changed by another user");
            }
            Check(entity, false);
            Entity before = current;
            Entity after = CloneEntity(entity);
            after.Version = entity.Version + 1;
            Type type = typeof(T);
            int id = entity.Id;
            Table(type)[id] = after;
            entity.Version = after.Version;
            Log(delegate { Table(type)[id] = before; });
        }

        public void Delete<T>(int id) where T : Entity, new()
        {
            if (BeforeWrite != null) BeforeWrite("Delete", typeof(T));
            Entity current;
            if (!Table(typeof(T)).TryGetValue(id, out current)) return;
            foreach (Type other in EntityCatalog.All)
            {
                foreach (PropertyInfo p in EntityMap.For(other).Columns)
                {
                    object[] refs = p.GetCustomAttributes(typeof(ReferencesAttribute), false);
                    if (refs.Length == 0 || ((ReferencesAttribute)refs[0]).Target != typeof(T)) continue;
                    foreach (Entity row in Table(other).Values)
                    {
                        if (Convert.ToInt32(p.GetValue(row, null)) == id)
                        {
                            throw new DatastoreException("FOREIGN KEY violation: " + other.Name + "." + p.Name + " still references " + typeof(T).Name + " " + id);
                        }
                    }
                }
            }
            Type type = typeof(T);
            Table(type).Remove(id);
            Log(delegate { Table(type)[id] = current; });
        }

        private void Check(Entity e, bool inserting)
        {
            Type type = e.GetType();
            EntityMap map = EntityMap.For(type);
            Dictionary<string, List<PropertyInfo>> groups = new Dictionary<string, List<PropertyInfo>>();
            foreach (PropertyInfo p in map.Columns)
            {
                object value = p.GetValue(e, null);
                if (p.Name != "Id" && p.Name != "Version") CheckColumn(type, p, value);
                object[] uq = p.GetCustomAttributes(typeof(UniqueAttribute), false);
                if (uq.Length > 0)
                {
                    string g = ((UniqueAttribute)uq[0]).Group ?? ("single:" + p.Name);
                    if (!groups.ContainsKey(g)) groups[g] = new List<PropertyInfo>();
                    groups[g].Add(p);
                }
            }
            foreach (KeyValuePair<string, List<PropertyInfo>> g in groups)
            {
                foreach (Entity other in Table(type).Values)
                {
                    if (other.Id == e.Id && !inserting) continue;
                    bool same = true;
                    foreach (PropertyInfo p in g.Value)
                    {
                        if (ValueCompare.Compare(p.GetValue(other, null), p.GetValue(e, null)) != 0) { same = false; break; }
                    }
                    if (same) throw new DatastoreException("UNIQUE constraint violation on " + map.Table + " (" + g.Key + ")");
                }
            }
        }

        private void CheckColumn(Type type, PropertyInfo p, object value)
        {
            string where = EntityMap.For(type).Table + "." + p.Name;
            string text = value as string;
            if (p.PropertyType == typeof(string))
            {
                if (text == null && !EntityMap.IsNullable(p)) throw new DatastoreException("NOT NULL violation: " + where);
                if (text != null && text.Length > EntityMap.MaxLength(p)) throw new DatastoreException("String truncation: " + where);
            }
            if (value is DateTime && (DateTime)value < MinDate) throw new DatastoreException("Date out of range: " + where);
            if (value is decimal && Math.Abs((decimal)value) >= 1000000000000m) throw new DatastoreException("Arithmetic overflow: " + where);
            object[] refs = p.GetCustomAttributes(typeof(ReferencesAttribute), false);
            if (refs.Length > 0 && value is int)
            {
                Type target = ((ReferencesAttribute)refs[0]).Target;
                if (!Table(target).ContainsKey((int)value))
                {
                    throw new DatastoreException("FOREIGN KEY violation: " + where + " = " + value + " has no " + target.Name);
                }
            }
        }

        private List<Entity> Filter(Type type, Query query)
        {
            EntityMap map = EntityMap.For(type);
            List<Entity> rows = new List<Entity>();
            foreach (Entity row in Table(type).Values)
            {
                bool ok = true;
                foreach (Criterion c in query.Criteria)
                {
                    if (!ValueCompare.Matches(map.Column(c.Column).GetValue(row, null), c))
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok) rows.Add(row);
            }
            return rows;
        }

        public List<T> Find<T>(Query query) where T : Entity, new()
        {
            EntityMap map = EntityMap.For<T>();
            List<Entity> rows = Filter(typeof(T), query);
            if (query.Ordering.Count > 0)
            {
                IList<KeyValuePair<string, bool>> order = query.Ordering;
                rows.Sort(delegate(Entity a, Entity b)
                {
                    foreach (KeyValuePair<string, bool> o in order)
                    {
                        PropertyInfo p = map.Column(o.Key);
                        int cmp = ValueCompare.Compare(p.GetValue(a, null), p.GetValue(b, null));
                        if (cmp != 0) return o.Value ? -cmp : cmp;
                    }
                    return a.Id.CompareTo(b.Id);
                });
            }
            List<T> result = new List<T>();
            foreach (Entity row in rows)
            {
                if (query.Limit > 0 && result.Count >= query.Limit) break;
                result.Add(Clone<T>(row));
            }
            return result;
        }

        public int Count<T>(Query query) where T : Entity, new()
        {
            return Filter(typeof(T), query).Count;
        }

        public decimal Sum<T>(string column, Query query) where T : Entity, new()
        {
            PropertyInfo p = EntityMap.For<T>().Column(column);
            decimal total = 0m;
            foreach (Entity row in Filter(typeof(T), query))
            {
                object v = p.GetValue(row, null);
                if (v != null) total += Convert.ToDecimal(v);
            }
            return total;
        }

        public void InTransaction(Action<IStore> work)
        {
            if (depth > 0)
            {
                work(this);
                return;
            }
            depth = 1;
            undo = new List<Action>();
            try
            {
                work(this);
            }
            catch
            {
                for (int i = undo.Count - 1; i >= 0; i--) undo[i]();
                throw;
            }
            finally
            {
                undo = null;
                depth = 0;
            }
        }

        /// <summary>Row count for a table type, used by the seed verification and tests.</summary>
        public int RowCount(Type t) { return Table(t).Count; }
    }
}
