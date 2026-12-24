// Authentication (stored salt/hash, lockout, sessions) and role enforcement at the service boundary.
using System;
using System.Collections.Generic;
using PropertyInsurance.Core;

namespace PropertyInsurance.Tests
{
    public static class SecurityTests
    {
        public static void Authentication()
        {
            using (Fx fx = new Fx())
            {
                string salt1 = PasswordHasher.NewSalt();
                string salt2 = PasswordHasher.NewSalt();
                T.Check("Salts differ", salt1 != salt2);
                string h1 = PasswordHasher.Derive("Secret-123456", salt1, 1000);
                T.Equal("Derive is deterministic for the same salt", h1, PasswordHasher.Derive("Secret-123456", salt1, 1000));
                T.Check("Different salt gives a different hash", h1 != PasswordHasher.Derive("Secret-123456", salt2, 1000));
                T.Check("Verify accepts the right password", PasswordHasher.Verify("Secret-123456", salt1, 1000, h1));
                T.Check("Verify rejects a wrong password", !PasswordHasher.Verify("Secret-123457", salt1, 1000, h1));

                T.Equal("Token hash is 64 hex characters", 64, TokenUtil.Hash(TokenUtil.NewToken()).Length);
                T.Check("Tokens are unique", TokenUtil.NewToken() != TokenUtil.NewToken());

                // login against the persisted credential row
                AppUser u = fx.Store.First<AppUser>(new Query().Eq("LoginName", "uw1"));
                Credential cred = fx.Store.First<Credential>(new Query().Eq("UserId", u.Id));
                T.Equal("Stored iteration count", 1000, cred.Iterations);
                T.Check("Stored hash is not the password", cred.Hash != Fx.Pw && cred.Hash.IndexOf(Fx.Pw) < 0);
                T.Check("Two users have different salts", cred.Salt != fx.Store.First<Credential>(new Query().Eq("UserId", fx.Agent.UserId)).Salt);

                string token = fx.App.Auth.Login("uw1", Fx.Pw);
                T.Check("Login returns a token", token != null && token.Length > 20);
                T.Equal("Only the token hash is stored", 1, fx.Store.Count<UserSession>(new Query().Eq("TokenHash", TokenUtil.Hash(token))));
                T.Equal("No session stores the raw token", 0, fx.Store.Count<UserSession>(new Query().Eq("TokenHash", token)));
                Principal p = fx.App.Auth.Resolve(token);
                T.Equal("Resolve returns the user", "uw1", p.LoginName);
                T.Check("Resolve returns the roles", p.IsInRole(Roles.Underwriter) && !p.IsInRole(Roles.Admin));

                T.Expect<AccessDeniedException>("Wrong password", "Login failed", delegate { fx.App.Auth.Login("uw1", "Wrong-Pass-1"); });
                T.Expect<AccessDeniedException>("Unknown user gets the same message", "Login failed", delegate { fx.App.Auth.Login("nobody", "Wrong-Pass-1"); });
                T.Check("Failed logins are audited as Denied", fx.Store.Count<AuditEntry>(new Query().Eq("Outcome", "Denied")) >= 2);
                T.Equal("Success resets the counter", 0, fx.Store.First<Credential>(new Query().Eq("UserId", u.Id)).FailedCount);

                // sessions
                T.Expect<AccessDeniedException>("Blank token", "Not signed in", delegate { fx.App.Auth.Resolve(""); });
                T.Expect<AccessDeniedException>("Unknown token", "Not signed in", delegate { fx.App.Auth.Resolve("not-a-token"); });
                fx.Clock.Set(fx.Clock.Now.AddMinutes(20));
                fx.App.Auth.Resolve(token);
                fx.Clock.Set(fx.Clock.Now.AddMinutes(20));
                fx.App.Auth.Resolve(token);
                T.Pass("Activity slides the session expiry");
                fx.Clock.Set(fx.Clock.Now.AddMinutes(31));
                T.Expect<AccessDeniedException>("Idle session expires", "Session expired", delegate { fx.App.Auth.Resolve(token); });

                string t2 = fx.App.Auth.Login("uw1", Fx.Pw);
                fx.App.Auth.Logout(t2);
                T.Expect<AccessDeniedException>("Logged-out token is dead", "Not signed in", delegate { fx.App.Auth.Resolve(t2); });
                fx.App.Auth.Logout(t2);
                T.Pass("Logout is idempotent");

                // lockout after five failures, unlocks after fifteen minutes
                for (int i = 0; i < 5; i++)
                {
                    T.Expect<AccessDeniedException>("Failure " + (i + 1) + " of 5", "Login failed", delegate { fx.App.Auth.Login("agent1", "Wrong-Pass-9"); });
                }
                T.Expect<AccessDeniedException>("Correct password is refused while locked", "temporarily locked", delegate { fx.App.Auth.Login("agent1", Fx.Pw); });
                fx.Clock.Set(fx.Clock.Now.AddMinutes(14));
                T.Expect<AccessDeniedException>("Still locked after 14 minutes", "temporarily locked", delegate { fx.App.Auth.Login("agent1", Fx.Pw); });
                fx.Clock.Set(fx.Clock.Now.AddMinutes(2));
                T.Check("Login works after the lock expires", fx.App.Auth.Login("agent1", Fx.Pw).Length > 20);

                // inactive users
                fx.App.Admin.SetActive(fx.Admin, fx.Adj2.UserId, false);
                T.Expect<AccessDeniedException>("Inactive user cannot sign in", "Login failed", delegate { fx.App.Auth.Login("adj2", Fx.Pw); });
                fx.App.Admin.SetActive(fx.Admin, fx.Adj2.UserId, true);
                T.Check("Reactivated user can sign in", fx.App.Auth.Login("adj2", Fx.Pw).Length > 20);

                // audit never carries the password
                bool leaked = false;
                foreach (AuditEntry a in fx.Store.Find<AuditEntry>(Query.All()))
                {
                    if ((a.Detail != null && a.Detail.IndexOf(Fx.Pw) >= 0) || (a.Detail != null && a.Detail.IndexOf("Wrong-Pass") >= 0)) leaked = true;
                }
                T.Check("No password appears in the audit trail", !leaked);
            }
        }

        public static void AuthorizationAndAdmin()
        {
            using (Fx fx = new Fx())
            {
                T.Expect<AccessDeniedException>("Null principal", "Not signed in", delegate { Authorization.Require(null, Roles.Admin); });
                Authorization.Require(fx.Admin, Roles.Billing);
                T.Pass("Admin passes every role check");
                T.Expect<AccessDeniedException>("Missing role", "Role BillingClerk is required", delegate { Authorization.Require(fx.Agent, Roles.Billing); });
                T.Expect<AccessDeniedException>("RequireAny names the choices", "One of the roles", delegate { Authorization.RequireAny(fx.Agent, Roles.Billing, Roles.Auditor); });
                Authorization.RequireAny(fx.Auditor, Roles.Billing, Roles.Auditor);
                T.Pass("RequireAny accepts one match");

                // password policy
                T.Expect<ValidationException>("Short password", "at least 10", delegate { fx.App.Auth.CreateUser(fx.Admin, "x1", "X", "x1@example.test", "Short1", new string[] { Roles.Agent }); });
                T.Expect<ValidationException>("Password needs a digit", "letter and a digit", delegate { fx.App.Auth.CreateUser(fx.Admin, "x1", "X", "x1@example.test", "OnlyLettersHere", new string[] { Roles.Agent }); });
                T.Expect<ValidationException>("Unknown role", "Unknown role", delegate { fx.App.Auth.CreateUser(fx.Admin, "x1", "X", "x1@example.test", Fx.Pw, new string[] { "Wizard" }); });
                T.Expect<BusinessRuleException>("Duplicate login", "already exists", delegate { fx.App.Auth.CreateUser(fx.Admin, "uw1", "X", "x@example.test", Fx.Pw, new string[] { Roles.Agent }); });
                T.Expect<AccessDeniedException>("Only Admin creates users", "Role Admin is required", delegate { fx.App.Auth.CreateUser(fx.Uw, "x2", "X", "x@example.test", Fx.Pw, new string[] { Roles.Agent }); });

                // change and reset password
                T.Expect<AccessDeniedException>("Wrong current password", "Current password is incorrect", delegate { fx.App.Auth.ChangePassword(fx.Agent, "nope", "NewPassw0rd-1"); });
                T.Expect<ValidationException>("New password must satisfy the policy", delegate { fx.App.Auth.ChangePassword(fx.Agent, Fx.Pw, "weak"); });
                fx.App.Auth.ChangePassword(fx.Agent, Fx.Pw, "NewPassw0rd-1");
                T.Expect<AccessDeniedException>("Old password no longer works", "Login failed", delegate { fx.App.Auth.Login("agent1", Fx.Pw); });
                T.Check("New password works", fx.App.Auth.Login("agent1", "NewPassw0rd-1").Length > 20);
                T.Expect<AccessDeniedException>("Only Admin resets passwords", "Role Admin is required", delegate { fx.App.Auth.ResetPassword(fx.Agent, fx.Uw.UserId, "ResetPassw0rd-1"); });
                fx.App.Auth.ResetPassword(fx.Admin, fx.Agent.UserId, "ResetPassw0rd-1");
                T.Check("Reset password works", fx.App.Auth.Login("agent1", "ResetPassw0rd-1").Length > 20);

                // administration
                T.Expect<AccessDeniedException>("Users list is Admin-only", delegate { fx.App.Admin.Users(fx.Agent); });
                T.Check("Admin sees all users", fx.App.Admin.Users(fx.Admin).Count >= 13);
                T.Expect<AccessDeniedException>("Audit search is for auditors", delegate { fx.App.Audit.Search(fx.Agent, null, null, null, null, 10); });
                T.Check("Auditor can search the audit trail", fx.App.Audit.Search(fx.Auditor, null, null, null, null, 10).Count > 0);
                T.Expect<AccessDeniedException>("Settings change is Admin-only", delegate { fx.App.Admin.SetSetting(fx.Uw, "RefundApprovalThreshold", "5"); });
                T.Expect<AccessDeniedException>("Rating factors are Admin-only", delegate
                {
                    RatingFactor f = new RatingFactor(); f.Category = "Roof"; f.FactorKey = "Asphalt"; f.Factor = 1.1m; f.Active = true;
                    fx.App.Underwriting.SaveRatingFactor(fx.Uw, f);
                });
                T.Expect<AccessDeniedException>("Treaties are for reinsurance analysts", delegate
                {
                    Treaty t = new Treaty(); t.TreatyNo = "TX1"; t.Name = "n"; t.Reinsurer = "r"; t.CededShare = 0.2m; t.RetentionLimit = 1m; t.TreatyLimit = 2m;
                    t.EffectiveFrom = fx.Today; t.EffectiveTo = fx.Today.AddYears(1); t.Active = true;
                    fx.App.Reinsurance.SaveTreaty(fx.Agent, t);
                });
                T.Expect<AccessDeniedException>("Customer search needs sign-in", "Not signed in", delegate { fx.App.Customers.Search(null, "x", null, null, 10); });
                T.Expect<AccessDeniedException>("Policy quote is for agents and underwriters", delegate
                {
                    int cust = fx.MakeCustomer();
                    int prop = fx.MakeProperty(cust);
                    fx.App.Policies.Quote(fx.Bill, fx.Request(cust, prop, 1));
                });
                T.Expect<AccessDeniedException>("Claims cannot be reported by billing clerks", delegate
                {
                    int pol = fx.BoundPolicy(1, -20);
                    FnolRequest f = new FnolRequest(); f.PolicyId = pol; f.LossDate = fx.Today.AddDays(-5); f.LossType = "Fire"; f.Description = "x";
                    fx.App.Claims.ReportLoss(fx.Bill, f);
                });
                T.Expect<AccessDeniedException>("Payments are for billing clerks", delegate
                {
                    int pol = fx.BoundPolicy(1, 1);
                    fx.App.Billing.RecordPayment(fx.Agent, fx.FirstInvoice(pol).Id, 10m, "Check", "R1");
                });
                T.Expect<AccessDeniedException>("Jobs are for operators", delegate { fx.App.Batch.Run(fx.Agent, "Expiration", fx.Today); });
                T.Expect<AccessDeniedException>("Reports need a role", delegate { fx.App.Reports.Policies(null, null, null, null); });

                // lock/unlock through admin
                for (int i = 0; i < 5; i++)
                {
                    try { fx.App.Auth.Login("billing2", "Wrong-Pass-9"); } catch (AccessDeniedException) { }
                }
                T.Expect<AccessDeniedException>("Locked", "temporarily locked", delegate { fx.App.Auth.Login("billing2", Fx.Pw); });
                fx.App.Admin.Unlock(fx.Admin, fx.Bill2.UserId);
                T.Check("Admin can unlock", fx.App.Auth.Login("billing2", Fx.Pw).Length > 20);

                // role change takes effect on the next resolve
                string token = fx.App.Auth.Login("reins1", Fx.Pw);
                T.Check("Before: not an auditor", !fx.App.Auth.Resolve(token).IsInRole(Roles.Auditor));
                fx.App.Admin.SetRoles(fx.Admin, fx.Reins.UserId, new string[] { Roles.Reinsurance, Roles.Auditor });
                T.Check("After: auditor", fx.App.Auth.Resolve(token).IsInRole(Roles.Auditor));
            }
        }
    }
}
