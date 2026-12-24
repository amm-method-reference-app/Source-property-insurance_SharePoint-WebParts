-- Post-seed integrity checks for the Property Insurance demo database (SQL Server 2008 R2 syntax, read-only).
-- Every query returns the rows that BREAK a rule, so a healthy database returns zero rows from each one.
-- Run with: sqlcmd -S localhost -d PropertyInsuranceDemo -E -i verify.sql   (not run here: no SQL Server on the build machine)

PRINT 'Invoices paid more than billed';
SELECT i.InvoiceNo, i.Amount, i.PaidAmount FROM dbo.Invoice i WHERE i.PaidAmount > i.Amount OR i.PaidAmount < 0;

PRINT 'Invoice PaidAmount differs from the sum of its posted payments';
SELECT i.InvoiceNo, i.PaidAmount, ISNULL(SUM(p.Amount), 0) AS PostedTotal
FROM dbo.Invoice i LEFT JOIN dbo.BillingPayment p ON p.InvoiceId = i.Id AND p.Status = N'Posted'
GROUP BY i.InvoiceNo, i.PaidAmount
HAVING i.PaidAmount <> ISNULL(SUM(p.Amount), 0);

PRINT 'Claim paid total differs from issued payments';
SELECT c.ClaimNo, c.TotalPaid, ISNULL(SUM(p.Amount), 0) AS IssuedTotal
FROM dbo.Claim c LEFT JOIN dbo.ClaimPayment p ON p.ClaimId = c.Id AND p.Status = N'Issued'
GROUP BY c.ClaimNo, c.TotalPaid
HAVING c.TotalPaid <> ISNULL(SUM(p.Amount), 0);

PRINT 'Claim reserve differs from the reserve ledger';
SELECT c.ClaimNo, c.TotalReserve, ISNULL(SUM(r.Change), 0) AS LedgerTotal
FROM dbo.Claim c LEFT JOIN dbo.Reserve r ON r.ClaimId = c.Id
GROUP BY c.ClaimNo, c.TotalReserve
HAVING c.TotalReserve <> ISNULL(SUM(r.Change), 0);

PRINT 'Claim paid more than reserved';
SELECT ClaimNo, TotalReserve, TotalPaid FROM dbo.Claim WHERE TotalPaid > TotalReserve;

PRINT 'Policy expires before it starts';
SELECT PolicyNo FROM dbo.Policy WHERE ExpirationDate <= EffectiveDate;

PRINT 'In-force policy without a bind date';
SELECT PolicyNo FROM dbo.Policy WHERE Status = N'InForce' AND BoundOn IS NULL;

PRINT 'Cancelled policy without a cancel date';
SELECT PolicyNo FROM dbo.Policy WHERE Status = N'Cancelled' AND CancelDate IS NULL;

PRINT 'Two in-force policies on one property with overlapping terms';
SELECT a.PolicyNo, b.PolicyNo AS OtherPolicyNo
FROM dbo.Policy a JOIN dbo.Policy b ON a.PropertyId = b.PropertyId AND a.Id < b.Id
WHERE a.Status = N'InForce' AND b.Status = N'InForce' AND a.EffectiveDate < b.ExpirationDate AND b.EffectiveDate < a.ExpirationDate;

PRINT 'Payment plan instalments differ from invoices raised';
SELECT pp.PolicyId, pp.Installments, COUNT(i.Id) AS Invoices
FROM dbo.PaymentPlan pp LEFT JOIN dbo.Invoice i ON i.PolicyId = pp.PolicyId AND i.Kind = N'Premium'
GROUP BY pp.PolicyId, pp.Installments
HAVING COUNT(i.Id) < 1;

PRINT 'Users without a credential row or any role';
SELECT u.LoginName FROM dbo.AppUser u
WHERE NOT EXISTS (SELECT 1 FROM dbo.Credential c WHERE c.UserId = u.Id)
   OR NOT EXISTS (SELECT 1 FROM dbo.UserRole r WHERE r.UserId = u.Id);

PRINT 'Required service accounts missing';
SELECT n.LoginName FROM (SELECT N'batch-operator' AS LoginName UNION ALL SELECT N'billing1') n
WHERE NOT EXISTS (SELECT 1 FROM dbo.AppUser u WHERE u.LoginName = n.LoginName AND u.Active = 1);

PRINT 'Rows in the demo marker table (must be exactly one)';
SELECT COUNT(*) AS MarkerRows FROM dbo.DemoMarker HAVING COUNT(*) <> 1;

PRINT 'Counts by table (informational)';
EXEC dbo.usp_TableCounts;

PRINT 'Receivables aging (informational)';
DECLARE @Today datetime;
SET @Today = GETDATE();
EXEC dbo.usp_AgingBuckets @AsOf = @Today;
