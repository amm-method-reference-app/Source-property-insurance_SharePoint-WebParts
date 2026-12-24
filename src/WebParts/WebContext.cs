// Per-request composition for the server-side web parts: configuration, session cookie, current user,
// one-time form nonces (CSRF and double-submit protection) and safe error messages.
using System;
using System.Collections.Specialized;
using System.Configuration;
using System.Text;
using System.Web;
using System.Web.Caching;
using PropertyInsurance.Core;

namespace PropertyInsurance.Web
{
    public static class WebContext
    {
        public const string CookieName = "PI_SESSION";
        private const string AppKey = "pi.app";
        private const string UserKey = "pi.user";
        private const string UserResolvedKey = "pi.user.resolved";

        private static readonly object gate = new object();
        private static string connectionString;
        private static NameValueCollection settings;

        private static void EnsureConfigured()
        {
            if (connectionString != null) return;
            lock (gate)
            {
                if (connectionString != null) return;
                ConnectionStringSettings cs = ConfigurationManager.ConnectionStrings["PropertyInsurance"];
                if (cs == null || Text.IsBlank(cs.ConnectionString))
                {
                    throw new DatastoreException("Connection string 'PropertyInsurance' is not configured in web.config");
                }
                settings = new NameValueCollection(ConfigurationManager.AppSettings);
                connectionString = cs.ConnectionString;
            }
        }

        /// <summary>SqlStore keeps transaction state in instance fields, so each HTTP request gets its own composition.</summary>
        public static AppServices Services()
        {
            HttpContext ctx = HttpContext.Current;
            if (ctx == null) throw new InvalidOperationException("No HTTP request is active");
            AppServices app = ctx.Items[AppKey] as AppServices;
            if (app == null)
            {
                EnsureConfigured();
                app = AppServices.Build(connectionString, settings);
                ctx.Items[AppKey] = app;
            }
            return app;
        }

        private const string TokenKey = "pi.token";

        public static string Token()
        {
            HttpContext ctx = HttpContext.Current;
            if (ctx.Items.Contains(TokenKey)) return ctx.Items[TokenKey] as string;
            HttpCookie c = ctx.Request.Cookies[CookieName];
            return c == null ? null : c.Value;
        }

        /// <summary>The signed-in user for this request, or null. The session is validated on every request.</summary>
        public static Principal CurrentUser()
        {
            HttpContext ctx = HttpContext.Current;
            if (ctx.Items[UserResolvedKey] != null) return ctx.Items[UserKey] as Principal;
            Principal user = null;
            string token = Token();
            if (!Text.IsBlank(token))
            {
                try { user = Services().Auth.Resolve(token); }
                catch (AccessDeniedException) { user = null; }
            }
            ctx.Items[UserKey] = user;
            ctx.Items[UserResolvedKey] = true;
            return user;
        }

        public static void SignIn(string token)
        {
            HttpContext ctx = HttpContext.Current;
            HttpCookie c = new HttpCookie(CookieName, token);
            c.HttpOnly = true;
            c.Secure = ctx.Request.IsSecureConnection;
            c.Path = "/";
            ctx.Response.Cookies.Add(c);
            ctx.Items[TokenKey] = token;
            ctx.Items.Remove(UserResolvedKey);
            ctx.Items.Remove(UserKey);
        }

        public static void SignOut()
        {
            HttpContext ctx = HttpContext.Current;
            string token = Token();
            if (!Text.IsBlank(token)) Services().Auth.Logout(token);
            HttpCookie c = new HttpCookie(CookieName, string.Empty);
            c.HttpOnly = true;
            c.Expires = DateTime.UtcNow.AddDays(-1);
            c.Path = "/";
            ctx.Response.Cookies.Add(c);
            ctx.Items[TokenKey] = null;
            ctx.Items[UserKey] = null;
            ctx.Items[UserResolvedKey] = true;
        }

        /// <summary>
        /// The value a form nonce is bound to: the session token when signed in, otherwise a random pre-login cookie,
        /// so the sign-in form is protected against forged and repeated posts as well.
        /// </summary>
        public static string NonceBinding()
        {
            string t = Token();
            if (!Text.IsBlank(t)) return t;
            HttpContext ctx = HttpContext.Current;
            string anon = ctx.Items["pi.anon"] as string;
            if (anon != null) return anon;
            HttpCookie c = ctx.Request.Cookies["PI_FORM"];
            if (c != null && !Text.IsBlank(c.Value) && c.Value.Length <= 64)
            {
                anon = c.Value;
            }
            else
            {
                anon = TokenUtil.NewToken();
                HttpCookie fresh = new HttpCookie("PI_FORM", anon);
                fresh.HttpOnly = true;
                fresh.Secure = ctx.Request.IsSecureConnection;
                fresh.Path = "/";
                ctx.Response.Cookies.Add(fresh);
            }
            ctx.Items["pi.anon"] = anon;
            return anon;
        }

        /// <summary>
        /// Turns an exception into text that is safe to show. Designed business messages are shown as they are; database and
        /// unexpected failures show only a reference number, and the detail goes to the error log.
        /// </summary>
        public static string Describe(Exception ex, string source, Principal user)
        {
            if (ex is ValidationException)
            {
                return string.Join(" ", new System.Collections.Generic.List<string>(((ValidationException)ex).Errors).ToArray());
            }
            if (ex is BusinessRuleException || ex is AccessDeniedException || ex is ConcurrencyException)
            {
                return ex.Message;
            }
            string reference = Guid.NewGuid().ToString();
            try
            {
                Services().Errors.Log(source, ex.GetType().Name + ": " + ex.Message, user == null ? null : user.LoginName, reference);
            }
            catch (Exception)
            {
                System.Diagnostics.Trace.TraceError("PropertyInsurance " + source + " " + reference + " " + ex.GetType().Name);
            }
            if (ex is DatastoreException)
            {
                return "The database is unavailable or rejected the request. Reference " + reference;
            }
            return "An unexpected error occurred. Reference " + reference;
        }
    }

    /// <summary>
    /// One-time form nonces. A nonce is bound to the session token, issued when a part is drawn and consumed by the first
    /// submit. A forged cross-site post has no valid nonce, and a repeated click or replay finds it already used.
    /// The cache is per process, so a farm needs sticky load balancing (documented limitation).
    /// </summary>
    public static class FormGuard
    {
        private static string Key(string sessionToken, string nonce)
        {
            return "pi.nonce." + TokenUtil.Hash(sessionToken + "|" + nonce);
        }

        public static string Issue(string sessionToken)
        {
            string nonce = TokenUtil.NewToken();
            HttpRuntime.Cache.Insert(Key(sessionToken, nonce), true, null, DateTime.UtcNow.AddMinutes(30), Cache.NoSlidingExpiration);
            return nonce;
        }

        public static bool Consume(string sessionToken, string nonce)
        {
            if (Text.IsBlank(nonce) || nonce.Length > 64) return false;
            return HttpRuntime.Cache.Remove(Key(sessionToken, nonce)) != null;
        }
    }
}
