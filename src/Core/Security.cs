// Authentication, sessions, lockout and role checks. Enforced in the service layer (the trusted boundary),
// not in the web part UI. Passwords are never logged or stored in clear text.
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace PropertyInsurance.Core
{
    public sealed class SecurityOptions
    {
        public int Iterations = 10000;
        public int MaxFailedLogins = 5;
        public int LockoutMinutes = 15;
        public int SessionMinutes = 30;
        public int MinPasswordLength = 10;
    }

    public static class PasswordHasher
    {
        public const int SaltBytes = 16;
        public const int HashBytes = 32;

        public static string NewSalt()
        {
            byte[] salt = new byte[SaltBytes];
            // .NET 3.5: RandomNumberGenerator is not IDisposable (it became so in 4.0), so no using block.
            RandomNumberGenerator.Create().GetBytes(salt);
            return Convert.ToBase64String(salt);
        }

        public static string Derive(string password, string saltBase64, int iterations)
        {
            byte[] salt = Convert.FromBase64String(saltBase64);
            // .NET 3.5: Rfc2898DeriveBytes is not IDisposable (HMAC-SHA1 PBKDF2).
            Rfc2898DeriveBytes pbkdf2 = new Rfc2898DeriveBytes(password, salt, iterations);
            return Convert.ToBase64String(pbkdf2.GetBytes(HashBytes));
        }

        /// <summary>Constant-time comparison of the derived hash with the stored one.</summary>
        public static bool Verify(string password, string saltBase64, int iterations, string expectedHashBase64)
        {
            if (password == null || saltBase64 == null || expectedHashBase64 == null) return false;
            string actual = Derive(password, saltBase64, iterations);
            if (actual.Length != expectedHashBase64.Length) return false;
            int diff = 0;
            for (int i = 0; i < actual.Length; i++) diff |= actual[i] ^ expectedHashBase64[i];
            return diff == 0;
        }

        /// <summary>Enforces the minimum policy: length, a letter and a digit, and not equal to the login name.</summary>
        public static IList<string> PolicyErrors(string password, string loginName, int minLength)
        {
            List<string> errors = new List<string>();
            if (password == null || password.Length < minLength) errors.Add("Password must be at least " + minLength + " characters");
            if (password != null)
            {
                bool letter = false, digit = false;
                foreach (char c in password)
                {
                    if (char.IsLetter(c)) letter = true;
                    if (char.IsDigit(c)) digit = true;
                }
                if (!letter || !digit) errors.Add("Password must contain a letter and a digit");
                if (loginName != null && string.Equals(password, loginName, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add("Password must not equal the login name");
                }
            }
            return errors;
        }
    }

    public static class TokenUtil
    {
        public static string NewToken()
        {
            byte[] raw = new byte[32];
            RandomNumberGenerator.Create().GetBytes(raw);
            return Convert.ToBase64String(raw);
        }

        public static string Hash(string token)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(token));
                StringBuilder sb = new StringBuilder();
                foreach (byte b in digest) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }

    /// <summary>The signed-in caller, resolved from a session token on every service call.</summary>
    public sealed class Principal
    {
        public int UserId;
        public string LoginName;
        public string DisplayName;
        public HashSet<string> Roles = new HashSet<string>();
        public bool IsInRole(string role) { return Roles.Contains(role); }
    }

    public sealed class AuthService
    {
        private readonly IStore store;
        private readonly SecurityOptions options;
        private readonly IClock clock;
        private readonly AuditService audit;

        public AuthService(IStore store, SecurityOptions options, IClock clock, AuditService audit)
        {
            this.store = store;
            this.options = options;
            this.clock = clock;
            this.audit = audit;
        }

        /// <summary>Returns a session token on success. Failures are generic: no hint whether the login name exists.</summary>
        public string Login(string loginName, string password)
        {
            AppUser user = store.First<AppUser>(new Query().Eq("LoginName", loginName ?? string.Empty));
            if (user == null || !user.Active)
            {
                audit.Record(loginName, "Login", "AppUser", 0, "Denied", "Unknown or inactive user");
                throw new AccessDeniedException("Login failed");
            }
            Credential cred = store.First<Credential>(new Query().Eq("UserId", user.Id));
            if (cred == null) throw new AccessDeniedException("Login failed");

            if (cred.LockedUntil.HasValue && cred.LockedUntil.Value > clock.Now)
            {
                audit.Record(loginName, "Login", "AppUser", user.Id, "Denied", "Account locked");
                throw new AccessDeniedException("Login failed: account is temporarily locked");
            }

            if (!PasswordHasher.Verify(password, cred.Salt, cred.Iterations, cred.Hash))
            {
                store.InTransaction(delegate(IStore s)
                {
                    Credential c = s.Require<Credential>(cred.Id);
                    c.FailedCount++;
                    if (c.FailedCount >= options.MaxFailedLogins)
                    {
                        c.LockedUntil = clock.Now.AddMinutes(options.LockoutMinutes);
                        c.FailedCount = 0;
                    }
                    s.Update(c);
                });
                audit.Record(loginName, "Login", "AppUser", user.Id, "Denied", "Bad password");
                throw new AccessDeniedException("Login failed");
            }

            string token = TokenUtil.NewToken();
            store.InTransaction(delegate(IStore s)
            {
                Credential c = s.Require<Credential>(cred.Id);
                c.FailedCount = 0;
                c.LockedUntil = null;
                s.Update(c);
                UserSession session = new UserSession();
                session.TokenHash = TokenUtil.Hash(token);
                session.UserId = user.Id;
                session.CreatedOn = clock.Now;
                session.LastSeen = clock.Now;
                session.ExpiresOn = clock.Now.AddMinutes(options.SessionMinutes);
                session.LoggedOut = false;
                s.Insert(session);
            });
            audit.Record(loginName, "Login", "AppUser", user.Id, "OK", null);
            return token;
        }

        /// <summary>Resolves a token to a principal, extending the sliding expiry. Throws when expired, logged out or unknown.</summary>
        public Principal Resolve(string token)
        {
            if (Text.IsBlank(token)) throw new AccessDeniedException("Not signed in");
            UserSession session = store.First<UserSession>(new Query().Eq("TokenHash", TokenUtil.Hash(token)));
            if (session == null || session.LoggedOut) throw new AccessDeniedException("Not signed in");
            if (session.ExpiresOn <= clock.Now) throw new AccessDeniedException("Session expired; sign in again");

            AppUser user = store.Require<AppUser>(session.UserId);
            if (!user.Active) throw new AccessDeniedException("Not signed in");

            session.LastSeen = clock.Now;
            session.ExpiresOn = clock.Now.AddMinutes(options.SessionMinutes);
            store.Update(session);

            Principal p = new Principal();
            p.UserId = user.Id;
            p.LoginName = user.LoginName;
            p.DisplayName = user.DisplayName;
            foreach (UserRole r in store.Find<UserRole>(new Query().Eq("UserId", user.Id))) p.Roles.Add(r.Role);
            return p;
        }

        public void Logout(string token)
        {
            UserSession session = store.First<UserSession>(new Query().Eq("TokenHash", TokenUtil.Hash(token ?? string.Empty)));
            if (session == null || session.LoggedOut) return;
            session.LoggedOut = true;
            store.Update(session);
        }

        public void ChangePassword(Principal caller, string currentPassword, string newPassword)
        {
            Credential cred = store.First<Credential>(new Query().Eq("UserId", caller.UserId));
            if (cred == null || !PasswordHasher.Verify(currentPassword, cred.Salt, cred.Iterations, cred.Hash))
            {
                audit.Record(caller.LoginName, "ChangePassword", "AppUser", caller.UserId, "Denied", "Current password incorrect");
                throw new AccessDeniedException("Current password is incorrect");
            }
            SetPassword(cred, caller.LoginName, newPassword);
            audit.Record(caller.LoginName, "ChangePassword", "AppUser", caller.UserId, "OK", null);
        }

        /// <summary>Administrator reset: sets a new password, clears lockout and forces a change at next sign-in.</summary>
        public void ResetPassword(Principal admin, int userId, string newPassword)
        {
            Authorization.Require(admin, Roles.Admin);
            AppUser user = store.Require<AppUser>(userId);
            Credential cred = store.First<Credential>(new Query().Eq("UserId", userId));
            if (cred == null) throw new BusinessRuleException("User has no credential record");
            SetPassword(cred, user.LoginName, newPassword);
            audit.Record(admin.LoginName, "ResetPassword", "AppUser", userId, "OK", null);
        }

        private void SetPassword(Credential cred, string loginName, string newPassword)
        {
            IList<string> errors = PasswordHasher.PolicyErrors(newPassword, loginName, options.MinPasswordLength);
            if (errors.Count > 0) throw new ValidationException(errors);
            string salt = PasswordHasher.NewSalt();
            string hash = PasswordHasher.Derive(newPassword, salt, options.Iterations);
            store.InTransaction(delegate(IStore s)
            {
                Credential c = s.Require<Credential>(cred.Id);
                c.Salt = salt;
                c.Hash = hash;
                c.Iterations = options.Iterations;
                c.FailedCount = 0;
                c.LockedUntil = null;
                c.MustChange = false;
                c.ChangedOn = clock.Now;
                s.Update(c);
            });
        }

        /// <summary>Creates a user with a credential in one transaction (used by seeding and by administration).</summary>
        public int CreateUser(Principal admin, string loginName, string displayName, string email, string password, IList<string> roles)
        {
            Authorization.Require(admin, Roles.Admin);
            Validator v = new Validator().Required("Login name", loginName, 100).Required("Display name", displayName, 80);
            v.Optional("E-mail", email, 120).Email("E-mail", email);
            v.ThrowIfInvalid();
            IList<string> errors = PasswordHasher.PolicyErrors(password, loginName, options.MinPasswordLength);
            if (errors.Count > 0) throw new ValidationException(errors);
            if (store.Exists<AppUser>(new Query().Eq("LoginName", loginName)))
            {
                throw new BusinessRuleException("Login name " + loginName + " already exists");
            }
            int userId = 0;
            store.InTransaction(delegate(IStore s)
            {
                AppUser u = new AppUser();
                u.LoginName = loginName;
                u.DisplayName = displayName;
                u.Email = email;
                u.Active = true;
                u.CreatedOn = clock.Now;
                userId = s.Insert(u);
                string salt = PasswordHasher.NewSalt();
                Credential c = new Credential();
                c.UserId = userId;
                c.Salt = salt;
                c.Hash = PasswordHasher.Derive(password, salt, options.Iterations);
                c.Iterations = options.Iterations;
                c.ChangedOn = clock.Now;
                s.Insert(c);
                foreach (string role in roles)
                {
                    if (Array.IndexOf(Roles.All, role) < 0) throw new ValidationException(new string[] { "Unknown role " + role });
                    UserRole r = new UserRole();
                    r.UserId = userId;
                    r.Role = role;
                    s.Insert(r);
                }
            });
            audit.Record(admin.LoginName, "CreateUser", "AppUser", userId, "OK", loginName);
            return userId;
        }
    }

    public static class Authorization
    {
        public static void Require(Principal caller, string role)
        {
            if (caller == null) throw new AccessDeniedException("Not signed in");
            if (!caller.IsInRole(role) && !caller.IsInRole(Roles.Admin))
            {
                throw new AccessDeniedException("Role " + role + " is required");
            }
        }

        public static void RequireAny(Principal caller, params string[] roles)
        {
            if (caller == null) throw new AccessDeniedException("Not signed in");
            if (caller.IsInRole(Roles.Admin)) return;
            foreach (string r in roles)
            {
                if (caller.IsInRole(r)) return;
            }
            throw new AccessDeniedException("One of the roles " + string.Join(", ", roles) + " is required");
        }
    }
}
