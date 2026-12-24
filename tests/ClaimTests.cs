// Claims: first notice of loss, status transitions, reserves, payment approval, fraud review, recoveries and reinsurance.
// The fixture's default claim has an initial reserve of 2,500.00 (setting DefaultInitialReserve).
using System;
using System.Collections.Generic;
using PropertyInsurance.Core;

namespace PropertyInsurance.Tests
{
    public static class ClaimTests
    {
        private static Claim Get(Fx fx, int id) { return fx.Store.Get<Claim>(id); }

        public static void ClaimLifecycle()
        {
            using (Fx fx = new Fx())
            {
                ClaimService cs = fx.App.Claims;
                int policy = fx.BoundPolicy(1, -20);
                FnolRequest f = new FnolRequest();
                f.PolicyId = policy; f.LossDate = fx.Today.AddDays(-10); f.LossType = "Water"; f.Description = "Burst pipe in the kitchen";

                FnolRequest badType = new FnolRequest();
                badType.PolicyId = policy; badType.LossDate = f.LossDate; badType.LossType = "Meteor"; badType.Description = "x";
                T.Expect<ValidationException>("loss type list", "Loss type", () => cs.ReportLoss(fx.Adj, badType));
                FnolRequest noText = new FnolRequest();
                noText.PolicyId = policy; noText.LossDate = f.LossDate; noText.LossType = "Water"; noText.Description = "";
                T.Expect<ValidationException>("description required", "Description", () => cs.ReportLoss(fx.Adj, noText));
                FnolRequest future = new FnolRequest();
                future.PolicyId = policy; future.LossDate = fx.Today.AddDays(1); future.LossType = "Water"; future.Description = "x";
                T.Expect<ValidationException>("loss date in the future", "Loss date", () => cs.ReportLoss(fx.Adj, future));
                FnolRequest early = new FnolRequest();
                early.PolicyId = policy; early.LossDate = fx.Today.AddDays(-25); early.LossType = "Water"; early.Description = "x";
                T.Expect<BusinessRuleException>("loss before the policy started", "outside the policy term", () => cs.ReportLoss(fx.Adj, early));
                T.Expect<BusinessRuleException>("quoted policy has no cover", "never bound", () => cs.ReportLoss(fx.Adj, Fnol(fx.QuotedPolicy(0), fx.Today.AddDays(-1), "Fire")));
                T.Expect<AccessDeniedException>("billing cannot report a loss", () => cs.ReportLoss(fx.Bill, f));
                T.Equal("failed reports wrote nothing", 0, fx.Store.Count<Claim>(new Query()));

                int id = cs.ReportLoss(fx.Agent, f);
                Claim c = Get(fx, id);
                T.Check("claim number", c.ClaimNo.StartsWith("CLM-"));
                T.Equal("opens as Open", Status.Open, c.Status);
                T.Equal("initial reserve", 2500m, c.TotalReserve);
                T.Equal("nothing paid", 0m, c.TotalPaid);
                T.Equal("reserve ledger row", 1, fx.Store.Count<Reserve>(new Query().Eq("ClaimId", id)));
                T.Equal("reserve running total", 2500m, fx.Store.First<Reserve>(new Query().Eq("ClaimId", id)).RunningTotal);
                T.Equal("FNOL activity", 1, fx.Store.Count<ClaimActivity>(new Query().Eq("ClaimId", id).Eq("Kind", "FNOL")));
                T.Equal("low fraud score", 25, c.FraudScore);
                T.Equal("no fraud flag", FraudState.None, c.FraudStatus);
                T.Expect<BusinessRuleException>("same loss twice", "already exists", () => cs.ReportLoss(fx.Adj, f));

                // loss after cancellation
                int cancelled = fx.BoundPolicy(1, -20);
                fx.App.Policies.Cancel(fx.Uw, cancelled, fx.Today.AddDays(-5), "Test");
                T.Expect<BusinessRuleException>("loss after cancellation", "after the policy was cancelled", () => cs.ReportLoss(fx.Adj, Fnol(cancelled, fx.Today.AddDays(-2), "Fire")));
                T.Check("loss before cancellation is covered", cs.ReportLoss(fx.Adj, Fnol(cancelled, fx.Today.AddDays(-10), "Fire")) > 0);

                // assignment and notes
                T.Expect<AccessDeniedException>("adjuster cannot assign", () => cs.Assign(fx.Adj, id, "adj2"));
                T.Expect<BusinessRuleException>("assignee must be an adjuster", "not a claims adjuster", () => cs.Assign(fx.Cm, id, "uw1"));
                T.Expect<BusinessRuleException>("unknown assignee", "Unknown or inactive", () => cs.Assign(fx.Cm, id, "nobody"));
                cs.Assign(fx.Cm, id, "adj1");
                T.Equal("assigned", "adj1", Get(fx, id).AssignedTo);
                T.Equal("assignee notified", 1, fx.Store.Count<Notification>(new Query().Eq("UserLogin", "adj1").Eq("EntityId", id)));
                cs.AddNote(fx.Adj, id, "Called the insured");
                T.Expect<ValidationException>("note required", "Note", () => cs.AddNote(fx.Adj, id, " "));
                T.Expect<AccessDeniedException>("auditor cannot add notes", () => cs.AddNote(fx.Auditor, id, "x"));
                ClaimDetail det = cs.Detail(fx.Auditor, id);
                T.Check("detail has activity", det.Activity.Count >= 3);
                T.Equal("detail has the policy", policy, det.Policy.Id);
                T.Equal("detail outstanding", 2500m, det.Outstanding);
                T.Expect<AccessDeniedException>("operator cannot read claims", () => cs.Detail(fx.Oper, id));

                // search
                T.Equal("search by status", 2, cs.Search(fx.Auditor, null, Status.Open, null, 0, 0).Count);
                T.Equal("search by assignee", 1, cs.Search(fx.Cm, null, null, "adj1", 0, 0).Count);
                T.Equal("search by number", 1, cs.Search(fx.Adj, c.ClaimNo, null, null, 0, 0).Count);
                T.Equal("search by policy", 1, cs.Search(fx.Adj, null, null, null, policy, 0).Count);
                T.Equal("search limit", 1, cs.Search(fx.Adj, null, null, null, 0, 1).Count);
                T.Expect<AccessDeniedException>("agent cannot search claims", () => cs.Search(fx.Agent, null, null, null, 0, 0));

                // transitions
                T.Expect<BusinessRuleException>("settle needs a payment", "no payments cannot be settled", () => cs.Settle(fx.Adj, id, "Agreed"));
                T.Expect<ValidationException>("settle needs a note", "Settlement note", () => cs.Settle(fx.Adj, id, ""));
                T.Expect<BusinessRuleException>("open claim cannot close", "cannot move from Open to Closed", () => cs.Close(fx.Adj, id, "x"));
                T.Expect<BusinessRuleException>("open claim cannot reopen", "cannot move from Open to Reopened", () => cs.Reopen(fx.Cm, id, "x"));
                cs.Investigate(fx.Adj, id);
                T.Equal("investigating", Status.Investigating, Get(fx, id).Status);
                T.Expect<AccessDeniedException>("adjuster cannot deny", () => cs.Deny(fx.Adj, id, "No cover"));
                T.Expect<ValidationException>("denial needs a reason", "Reason", () => cs.Deny(fx.Cm, id, ""));
                cs.Deny(fx.Cm, id, "Excluded peril");
                T.Equal("denied", Status.Denied, Get(fx, id).Status);
                T.Expect<BusinessRuleException>("no payments on a denied claim", "No payments can be requested on a Denied claim", () => cs.RequestPayment(fx.Adj, id, "Payee", "Indemnity", 10m));
                T.Expect<BusinessRuleException>("no reserve change on a denied claim", "Reserves cannot change", () => cs.ChangeReserve(fx.Adj, id, "Indemnity", 10m, "x"));
                cs.Close(fx.Adj, id, "Denied and closed");
                Claim closed = Get(fx, id);
                T.Equal("closed", Status.Closed, closed.Status);
                T.Equal("close reason", "Denied and closed", closed.CloseReason);
                T.Equal("unused reserve released", 0m, closed.TotalReserve);
                T.Expect<BusinessRuleException>("closed claim cannot be reassigned", "closed claim", () => cs.Assign(fx.Cm, id, "adj2"));
                T.Expect<AccessDeniedException>("adjuster cannot reopen", () => cs.Reopen(fx.Adj, id, "x"));
                cs.Reopen(fx.Cm, id, "New evidence");
                T.Equal("reopened", Status.Reopened, Get(fx, id).Status);
                T.Check("close reason cleared", Get(fx, id).CloseReason == null);
                cs.Investigate(fx.Adj, id);
                T.Equal("reopened claim can be investigated", Status.Investigating, Get(fx, id).Status);

                // settlement and closure of a paid claim
                int paid = fx.MakePaidClaim(1000m);
                T.Equal("paid total", 1000m, Get(fx, paid).TotalPaid);
                T.Expect<BusinessRuleException>("a claim with payments cannot be denied", "cannot be denied", () => cs.Deny(fx.Cm, paid, "Too late"));
                int pending = cs.RequestPayment(fx.Adj, paid, "Contractor", "Expense", 200m);
                cs.Settle(fx.Adj, paid, "Agreed amount");
                T.Equal("settled", Status.Settled, Get(fx, paid).Status);
                T.Expect<BusinessRuleException>("settled claim cannot be denied", "cannot move from Settled to Denied", () => cs.Deny(fx.Cm, paid, "x"));
                T.Expect<BusinessRuleException>("open payment requests block closure", "Resolve pending payments", () => cs.Close(fx.Adj, paid, "Done"));
                cs.RejectPayment(fx.Adj2, pending, "Not needed");
                cs.Close(fx.Adj, paid, "Paid in full");
                Claim paidClosed = Get(fx, paid);
                T.Equal("reserve released down to the paid amount", 1000m, paidClosed.TotalReserve);
                T.Equal("closure reserve ledger", -1500m, fx.Store.Find<Reserve>(new Query().Eq("ClaimId", paid).Desc("Id"))[0].Change);
                T.Equal("nothing outstanding", 0m, ClaimRules.Outstanding(paidClosed));
                cs.Reopen(fx.Cm, paid, "Supplement received");
                T.Equal("payments allowed on a reopened claim", Status.Pending, fx.Store.Get<ClaimPayment>(CheckReopenPayment(fx, paid)).Status);
            }
        }

        private static int CheckReopenPayment(Fx fx, int claimId)
        {
            fx.App.Claims.ChangeReserve(fx.Adj, claimId, "Indemnity", 300m, "Supplement");
            return fx.App.Claims.RequestPayment(fx.Adj, claimId, "Synthetic Payee", "Indemnity", 250m);
        }

        private static FnolRequest Fnol(int policyId, DateTime loss, string type)
        {
            FnolRequest f = new FnolRequest();
            f.PolicyId = policyId; f.LossDate = loss; f.LossType = type; f.Description = "Synthetic loss";
            return f;
        }

        public static void ApprovalsAndReserves()
        {
            using (Fx fx = new Fx())
            {
                ClaimService cs = fx.App.Claims;
                int id = fx.MakeClaim();

                T.Expect<ValidationException>("payee required", "Payee", () => cs.RequestPayment(fx.Adj, id, "", "Indemnity", 10m));
                T.Expect<ValidationException>("amount positive", "Amount", () => cs.RequestPayment(fx.Adj, id, "P", "Indemnity", 0m));
                T.Expect<ValidationException>("amount decimals", "decimal", () => cs.RequestPayment(fx.Adj, id, "P", "Indemnity", 1.234m));
                T.Expect<ValidationException>("category list", "Category", () => cs.RequestPayment(fx.Adj, id, "P", "Bonus", 10m));
                T.Expect<AccessDeniedException>("auditor cannot request payments", () => cs.RequestPayment(fx.Auditor, id, "P", "Indemnity", 10m));
                T.Expect<BusinessRuleException>("more than the reserve", "exceeds the outstanding reserve", () => cs.RequestPayment(fx.Adj, id, "P", "Indemnity", 2600m));

                int first = cs.RequestPayment(fx.Adj, id, "Roofer Ltd", "Indemnity", 2000m);
                T.Equal("pending payment", Status.Pending, fx.Store.Get<ClaimPayment>(first).Status);
                T.Expect<BusinessRuleException>("pending payments reduce what is available", "outstanding reserve 500.00", () => cs.RequestPayment(fx.Adj, id, "Other", "Indemnity", 600m));
                T.Expect<BusinessRuleException>("requester cannot approve", "different person", () => cs.ApprovePayment(fx.Adj, first));
                T.Expect<AccessDeniedException>("auditor cannot approve", () => cs.ApprovePayment(fx.Auditor, first));
                T.Expect<BusinessRuleException>("pending payment cannot be issued", "Only an approved payment", () => cs.IssuePayment(fx.Adj, first));
                cs.ApprovePayment(fx.Adj2, first);
                T.Equal("approved by", "adj2", fx.Store.Get<ClaimPayment>(first).ApprovedBy);
                T.Expect<BusinessRuleException>("approve once", "already Approved", () => cs.ApprovePayment(fx.Cm, first));
                T.Equal("approval does not move money", 0m, Get(fx, id).TotalPaid);
                cs.IssuePayment(fx.Oper, first);
                Claim c = Get(fx, id);
                T.Equal("issued payment is paid", 2000m, c.TotalPaid);
                T.Equal("payment status", Status.Issued, fx.Store.Get<ClaimPayment>(first).Status);
                T.Equal("outstanding", 500m, ClaimRules.Outstanding(c));
                T.Expect<BusinessRuleException>("issue once", "Only an approved payment", () => cs.IssuePayment(fx.Adj, first));
                T.Expect<BusinessRuleException>("reject needs an open payment", "already Issued", () => cs.RejectPayment(fx.Adj, first, "x"));

                // reserves
                T.Expect<ValidationException>("reserve change not zero", "must not be zero", () => cs.ChangeReserve(fx.Adj, id, "Indemnity", 0m, "x"));
                T.Expect<ValidationException>("reserve reason", "Reason", () => cs.ChangeReserve(fx.Adj, id, "Indemnity", 10m, ""));
                T.Expect<ValidationException>("reserve category", "Category", () => cs.ChangeReserve(fx.Adj, id, "Fees", 10m, "x"));
                T.Expect<BusinessRuleException>("reserve below zero", "below zero", () => cs.ChangeReserve(fx.Adj, id, "Indemnity", -3000m, "x"));
                T.Expect<BusinessRuleException>("reserve below paid", "below the amount already paid", () => cs.ChangeReserve(fx.Adj, id, "Indemnity", -1000m, "x"));
                T.Equal("failed changes left the reserve", 2500m, Get(fx, id).TotalReserve);
                cs.ChangeReserve(fx.Adj, id, "Indemnity", 500m, "Contents added");
                T.Equal("increased", 3000m, Get(fx, id).TotalReserve);
                List<Reserve> ledger = fx.Store.Find<Reserve>(new Query().Eq("ClaimId", id).Asc("Id"));
                T.Equal("ledger rows", 2, ledger.Count);
                T.Equal("running total on the ledger", 3000m, ledger[1].RunningTotal);
                T.Expect<BusinessRuleException>("reserve above the limit needs a manager", "need a claims manager", () => cs.ChangeReserve(fx.Adj, id, "Indemnity", 48000m, "Large loss"));
                cs.ChangeReserve(fx.Cm, id, "Indemnity", 48000m, "Large loss");
                T.Equal("manager may raise it", 51000m, Get(fx, id).TotalReserve);
                cs.ChangeReserve(fx.Adj, id, "Indemnity", -1000m, "Adjusted down");
                T.Equal("anyone may lower it", 50000m, Get(fx, id).TotalReserve);

                // threshold approval
                int big = cs.RequestPayment(fx.Adj, id, "Builder Ltd", "Indemnity", 6000m);
                T.Expect<BusinessRuleException>("large payments need a manager", "need a claims manager", () => cs.ApprovePayment(fx.Adj2, big));
                cs.ApprovePayment(fx.Cm, big);
                T.Equal("manager approved", Status.Approved, fx.Store.Get<ClaimPayment>(big).Status);
                cs.RejectPayment(fx.Adj, big, "Quote too high");
                T.Equal("approved payments can still be rejected", Status.Rejected, fx.Store.Get<ClaimPayment>(big).Status);
                T.Expect<ValidationException>("reject reason", "Reason", () => cs.RejectPayment(fx.Adj, cs.RequestPayment(fx.Adj, id, "P", "Legal", 50m), ""));
                T.Equal("paid total unchanged by rejected payment", 2000m, Get(fx, id).TotalPaid);

                // the reserve may be lowered after approval, and issuing is then refused
                int late = cs.RequestPayment(fx.Cm, id, "Late Payee", "Expense", 100m);
                cs.ApprovePayment(fx.Adj, late);
                cs.ChangeReserve(fx.Adj, id, "Indemnity", -48000m, "Reduce");
                T.Equal("reserve now equals paid plus 0", 2000m, Get(fx, id).TotalReserve);
                T.Expect<BusinessRuleException>("issue beyond the reserve", "exceeds the outstanding reserve", () => cs.IssuePayment(fx.Adj, late));
                T.Equal("payment stays approved", Status.Approved, fx.Store.Get<ClaimPayment>(late).Status);
            }

            using (Fx fx = new Fx())
            {
                // reinsurance: 40% quota share above a 100,000 retention, loss limit 300.00 in total
                fx.AddTreaty("TR-1", 0.40m, 100000m, 300m);
                int policy = fx.BoundPolicy(1, -20);
                Cession premium = fx.Store.First<Cession>(new Query().Eq("PolicyId", policy).Eq("Kind", "Premium"));
                T.Equal("premium ceded", 269.32m, premium.Amount);
                int claim = fx.NewClaim(policy, -10, "Water");
                ClaimService cs = fx.App.Claims;
                int p1 = cs.RequestPayment(fx.Adj, claim, "Payee", "Indemnity", 500m);
                cs.ApprovePayment(fx.Adj2, p1);
                cs.IssuePayment(fx.Adj, p1);
                Cession loss = fx.Store.First<Cession>(new Query().Eq("ClaimId", claim).Eq("Kind", "Loss"));
                T.Equal("loss ceded", 200.00m, loss.Amount);
                int p2 = cs.RequestPayment(fx.Adj, claim, "Payee", "Indemnity", 500m);
                cs.ApprovePayment(fx.Adj2, p2);
                cs.IssuePayment(fx.Adj, p2);
                T.Equal("second loss share only fills the remaining limit", 2, fx.Store.Count<Cession>(new Query().Eq("ClaimId", claim)));
                T.Equal("treaty limit reached", 300m, fx.Store.Sum<Cession>("Amount", new Query().Eq("Kind", "Loss")));
                int p3 = cs.RequestPayment(fx.Adj, claim, "Payee", "Indemnity", 100m);
                cs.ApprovePayment(fx.Adj2, p3);
                cs.IssuePayment(fx.Adj, p3);
                T.Equal("no further cession once the limit is used", 2, fx.Store.Count<Cession>(new Query().Eq("ClaimId", claim)));
                List<string[]> pos = fx.App.Reinsurance.TreatyPosition(fx.Reins);
                T.Equal("one treaty in the position report", 1, pos.Count);
                T.Equal("remaining limit in the report", "0.00", pos[0][4]);
                T.Expect<AccessDeniedException>("agent cannot read the position", () => fx.App.Reinsurance.TreatyPosition(fx.Agent));
            }

            using (Fx fx = new Fx())
            {
                Treaty t = new Treaty();
                t.TreatyNo = "TR-X"; t.Name = "Bad"; t.Reinsurer = "Synthetic Re"; t.CededShare = 0.95m; t.RetentionLimit = 0m; t.TreatyLimit = 100m;
                t.EffectiveFrom = fx.Today; t.EffectiveTo = fx.Today.AddYears(1); t.Active = true;
                T.Expect<ValidationException>("share above 90%", "Ceded share", () => fx.App.Reinsurance.SaveTreaty(fx.Reins, t));
                t.CededShare = 0.5m;
                T.Expect<AccessDeniedException>("only reinsurance saves treaties", () => fx.App.Reinsurance.SaveTreaty(fx.Uw, t));
                int id = fx.App.Reinsurance.SaveTreaty(fx.Reins, t);
                Treaty again = new Treaty();
                again.TreatyNo = "TR-X"; again.Name = "Renamed"; again.Reinsurer = "Synthetic Re"; again.CededShare = 0.5m; again.TreatyLimit = 100m;
                again.EffectiveFrom = fx.Today; again.EffectiveTo = fx.Today.AddYears(1); again.Active = true;
                T.Equal("saving the same number updates the row", id, fx.App.Reinsurance.SaveTreaty(fx.Reins, again));
                T.Equal("one treaty", 1, fx.Store.Count<Treaty>(new Query()));
                T.Equal("name changed", "Renamed", fx.Store.Get<Treaty>(id).Name);
                T.Equal("list", 1, fx.App.Reinsurance.Treaties(fx.Uw).Count);
            }
        }

        public static void FraudAndRecovery()
        {
            using (Fx fx = new Fx())
            {
                ClaimService cs = fx.App.Claims;
                // Two earlier claims on a policy effective 30 days ago, then a late report of a loss just after inception.
                int policy = fx.BoundPolicy(1, -30);
                int a = fx.NewClaim(policy, -5, "Water");
                int b = fx.NewClaim(policy, -6, "Hail");
                T.Equal("first claim scores for early loss only", 25, Get(fx, a).FraudScore);
                T.Equal("second claim", 25, Get(fx, b).FraudScore);
                fx.Clock.AdvanceDays(40);
                int c = fx.NewClaim(policy, -65, "Wind");
                Claim cc = Get(fx, c);
                // early in term +25, reported more than 30 days late +15, two earlier claims +20
                T.Equal("late third claim score", 60, cc.FraudScore);
                T.Equal("flagged for review", FraudState.Review, cc.FraudStatus);

                T.Equal("fraud queue", 1, cs.FraudQueue(fx.Cm).Count);
                T.Equal("auditor may read the queue", 1, cs.FraudQueue(fx.Auditor).Count);
                T.Expect<AccessDeniedException>("adjuster cannot read the queue", () => cs.FraudQueue(fx.Adj));
                T.Expect<BusinessRuleException>("payments blocked in review", "fraud review", () => cs.RequestPayment(fx.Adj, c, "P", "Indemnity", 10m));
                T.Expect<BusinessRuleException>("settlement blocked in review", "cannot be settled", () => cs.Settle(fx.Adj, c, "x"));
                T.Expect<AccessDeniedException>("adjuster cannot review", () => cs.ReviewFraud(fx.Adj, c, false, "x"));
                T.Expect<ValidationException>("review note", "Review note", () => cs.ReviewFraud(fx.Cm, c, true, ""));
                T.Expect<BusinessRuleException>("only flagged claims are reviewed", "not awaiting fraud review", () => cs.ReviewFraud(fx.Cm, a, true, "x"));
                cs.ReviewFraud(fx.Cm, c, true, "Documents do not match");
                T.Equal("confirmed", FraudState.Confirmed, Get(fx, c).FraudStatus);
                T.Equal("queue is empty", 0, cs.FraudQueue(fx.Cm).Count);
                T.Expect<BusinessRuleException>("payments stay blocked once confirmed", "fraud confirmed", () => cs.RequestPayment(fx.Adj, c, "P", "Indemnity", 10m));
                T.Expect<BusinessRuleException>("review once", "not awaiting fraud review", () => cs.ReviewFraud(fx.Cm, c, false, "x"));

                // a payment approved before the claim was flagged cannot be issued
                int pay = cs.RequestPayment(fx.Adj, a, "Payee", "Indemnity", 100m);
                cs.ApprovePayment(fx.Adj2, pay);
                T.Check("rescoring an unchanged claim does not flag it", !cs.Rescore(fx.Oper, a));
                cs.ChangeReserve(fx.Cm, a, "Indemnity", 150000m, "Total loss estimate");
                // early +25, two other claims +20, reserve above half the replacement value +20
                T.Check("rescoring flags the claim", cs.Rescore(fx.Oper, a));
                T.Equal("score after reserve increase", 65, Get(fx, a).FraudScore);
                T.Equal("in review", FraudState.Review, Get(fx, a).FraudStatus);
                T.Check("flagging happens once", !cs.Rescore(fx.Oper, a));
                T.Expect<AccessDeniedException>("agent cannot rescore", () => cs.Rescore(fx.Agent, a));
                T.Expect<BusinessRuleException>("issue blocked by the flag", "fraud review", () => cs.IssuePayment(fx.Adj, pay));
                T.Equal("nothing was paid", 0m, Get(fx, a).TotalPaid);
                cs.ReviewFraud(fx.Cm, a, false, "Reviewed with the insured");
                T.Equal("cleared", FraudState.Cleared, Get(fx, a).FraudStatus);
                cs.IssuePayment(fx.Adj, pay);
                T.Equal("cleared claims can be paid", 100m, Get(fx, a).TotalPaid);
                T.Check("a cleared claim is not flagged again", !cs.Rescore(fx.Oper, a));
            }

            using (Fx fx = new Fx())
            {
                ClaimService cs = fx.App.Claims;
                int unpaid = fx.MakeClaim();
                T.Expect<BusinessRuleException>("recovery needs a paid claim", "needs a paid claim", () => cs.OpenRecovery(fx.Adj, unpaid, "Subrogation", "Other Insurer", 100m));

                int claim = fx.MakePaidClaim(1000m);
                T.Expect<ValidationException>("recovery kind", "Kind must be", () => cs.OpenRecovery(fx.Adj, claim, "Gift", "Party", 100m));
                T.Expect<ValidationException>("recovery party", "Party", () => cs.OpenRecovery(fx.Adj, claim, "Salvage", "", 100m));
                T.Expect<ValidationException>("recovery amount", "Expected amount", () => cs.OpenRecovery(fx.Adj, claim, "Salvage", "Yard", 0m));
                T.Expect<AccessDeniedException>("auditor cannot open recoveries", () => cs.OpenRecovery(fx.Auditor, claim, "Salvage", "Yard", 100m));
                int r1 = cs.OpenRecovery(fx.Adj, claim, "Subrogation", "Other Insurer", 600m);
                T.Equal("recovery opens", Status.Open, fx.Store.Get<Recovery>(r1).Status);
                cs.RecordRecovery(fx.Adj, r1, 400m);
                T.Equal("partly recovered", 400m, fx.Store.Get<Recovery>(r1).Recovered);
                T.Equal("claim total recovered", 400m, Get(fx, claim).TotalRecovered);
                T.Expect<BusinessRuleException>("more than expected", "would exceed the expected", () => cs.RecordRecovery(fx.Adj, r1, 300m));
                T.Expect<ValidationException>("recovered amount positive", "Amount", () => cs.RecordRecovery(fx.Adj, r1, -5m));
                cs.RecordRecovery(fx.Adj, r1, 200m);
                T.Equal("fully recovered closes it", Status.Closed, fx.Store.Get<Recovery>(r1).Status);
                T.Expect<BusinessRuleException>("closed recovery", "Recovery is Closed", () => cs.RecordRecovery(fx.Adj, r1, 1m));
                int r2 = cs.OpenRecovery(fx.Cm, claim, "Salvage", "Salvage Yard", 800m);
                T.Expect<BusinessRuleException>("recoveries cannot exceed the amount paid", "cannot exceed the amount paid", () => cs.RecordRecovery(fx.Adj, r2, 500m));
                T.Equal("failed recovery changed nothing", 600m, Get(fx, claim).TotalRecovered);
                cs.RecordRecovery(fx.Adj, r2, 400m);
                T.Equal("total recovered equals the paid amount", 1000m, Get(fx, claim).TotalRecovered);
                T.Equal("recoveries on the detail", 2, cs.Detail(fx.Auditor, claim).Recoveries.Count);
            }

            using (Fx fx = new Fx())
            {
                ClaimService cs = fx.App.Claims;
                int id = fx.MakeClaim();
                cs.ChangeReserve(fx.Adj, id, "Indemnity", -2000m, "Estimate lowered");
                T.Equal("reserve below the minimum", 500m, Get(fx, id).TotalReserve);
                T.Expect<AccessDeniedException>("adjuster cannot run top-up", () => cs.TopUpLowReserves(fx.Adj));
                T.Equal("one claim topped up", 1, cs.TopUpLowReserves(fx.Oper));
                T.Equal("raised to the minimum", 1000m, Get(fx, id).TotalReserve);
                T.Equal("second run changes nothing", 0, cs.TopUpLowReserves(fx.Oper));
            }
        }
    }
}
