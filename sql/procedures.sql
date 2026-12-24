-- Stored procedures for the Property Insurance demo database (SQL Server 2008 R2 syntax).
-- Apply after schema.sql, in the same empty local demo database (DbTool init does this). Read-only reporting procedures.

CREATE PROCEDURE [dbo].[usp_TableCounts]
AS
BEGIN
    SET NOCOUNT ON;
    SELECT CAST(N'DemoMarker' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[DemoMarker] UNION ALL
    SELECT CAST(N'Sequence' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Sequence] UNION ALL
    SELECT CAST(N'AppUser' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[AppUser] UNION ALL
    SELECT CAST(N'UserRole' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[UserRole] UNION ALL
    SELECT CAST(N'Credential' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Credential] UNION ALL
    SELECT CAST(N'UserSession' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[UserSession] UNION ALL
    SELECT CAST(N'ConfigSetting' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[ConfigSetting] UNION ALL
    SELECT CAST(N'LookupValue' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[LookupValue] UNION ALL
    SELECT CAST(N'Customer' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Customer] UNION ALL
    SELECT CAST(N'Property' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Property] UNION ALL
    SELECT CAST(N'Policy' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Policy] UNION ALL
    SELECT CAST(N'Coverage' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Coverage] UNION ALL
    SELECT CAST(N'PolicyTransaction' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[PolicyTransaction] UNION ALL
    SELECT CAST(N'RatingFactor' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[RatingFactor] UNION ALL
    SELECT CAST(N'Moratorium' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Moratorium] UNION ALL
    SELECT CAST(N'Referral' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Referral] UNION ALL
    SELECT CAST(N'Claim' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Claim] UNION ALL
    SELECT CAST(N'ClaimActivity' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[ClaimActivity] UNION ALL
    SELECT CAST(N'Reserve' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Reserve] UNION ALL
    SELECT CAST(N'ClaimPayment' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[ClaimPayment] UNION ALL
    SELECT CAST(N'Recovery' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Recovery] UNION ALL
    SELECT CAST(N'Invoice' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Invoice] UNION ALL
    SELECT CAST(N'BillingPayment' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[BillingPayment] UNION ALL
    SELECT CAST(N'Refund' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Refund] UNION ALL
    SELECT CAST(N'PaymentPlan' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[PaymentPlan] UNION ALL
    SELECT CAST(N'Commission' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Commission] UNION ALL
    SELECT CAST(N'Treaty' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Treaty] UNION ALL
    SELECT CAST(N'Cession' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Cession] UNION ALL
    SELECT CAST(N'Document' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Document] UNION ALL
    SELECT CAST(N'Template' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Template] UNION ALL
    SELECT CAST(N'Correspondence' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Correspondence] UNION ALL
    SELECT CAST(N'TaskItem' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[TaskItem] UNION ALL
    SELECT CAST(N'Notification' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[Notification] UNION ALL
    SELECT CAST(N'AuditEntry' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[AuditEntry] UNION ALL
    SELECT CAST(N'JobRun' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[JobRun] UNION ALL
    SELECT CAST(N'ErrorLog' AS nvarchar(40)) AS TableName, COUNT(*) AS RowCnt FROM [dbo].[ErrorLog];
END
GO

-- Open invoice balance bucketed by days past due, matching BillingService.Aging in the application.
CREATE PROCEDURE [dbo].[usp_AgingBuckets]
    @AsOf datetime
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Day datetime;
    SET @Day = DATEADD(day, DATEDIFF(day, 0, @AsOf), 0);
    SELECT b.Bucket, CAST(ISNULL(SUM(b.Open_), 0) AS decimal(14,2)) AS OpenAmount
    FROM (
        SELECT CASE
                   WHEN DATEDIFF(day, i.DueDate, @Day) <= 0 THEN N'Current'
                   WHEN DATEDIFF(day, i.DueDate, @Day) <= 30 THEN N'1-30'
                   WHEN DATEDIFF(day, i.DueDate, @Day) <= 60 THEN N'31-60'
                   ELSE N'61+' END AS Bucket,
               i.Amount - i.PaidAmount AS Open_
        FROM [dbo].[Invoice] i
        WHERE i.Status NOT IN (N'Void', N'Paid') AND i.Amount - i.PaidAmount > 0
        UNION ALL SELECT N'Current', 0 UNION ALL SELECT N'1-30', 0 UNION ALL SELECT N'31-60', 0 UNION ALL SELECT N'61+', 0
    ) b
    GROUP BY b.Bucket
    ORDER BY CASE b.Bucket WHEN N'Current' THEN 1 WHEN N'1-30' THEN 2 WHEN N'31-60' THEN 3 ELSE 4 END;
END
GO
