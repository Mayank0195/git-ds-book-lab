# Create RetailDB in SQL Server Express LocalDB on the Windows runner and load the CSV files.
$ErrorActionPreference = 'Stop'
sqllocaldb start MSSQLLocalDB | Out-Null
$srv = '(localdb)\MSSQLLocalDB'
sqlcmd -S $srv -E -b -i models\retaildb.sql | Out-Null
$data = (Resolve-Path data).Path
$loads = [ordered]@{ Regions='regions.csv'; Salespeople='salespeople.csv'; Customers='customers.csv'; Products='products.csv'; Sales='sales.csv'; Returns='returns.csv'; Targets='targets.csv' }
foreach ($t in $loads.Keys) {
  $f = Join-Path $data $loads[$t]
  sqlcmd -S $srv -E -b -d RetailDB -Q "BULK INSERT dbo.$t FROM '$f' WITH (FORMAT = 'CSV', FIRSTROW = 2, CODEPAGE = '65001', KEEPNULLS, TABLOCK);" | Out-Null
  $n = sqlcmd -S $srv -E -d RetailDB -h -1 -W -Q "SET NOCOUNT ON; SELECT COUNT(*) FROM dbo.$t"
  "LocalDB dbo.${t}: $($n.Trim()) rows"
}
