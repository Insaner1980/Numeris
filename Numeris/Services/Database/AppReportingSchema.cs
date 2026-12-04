namespace Numeris.Services.Database;

internal static class AppReportingSchema
{
    internal const string V13 = """
        ALTER TABLE app_report_rows ADD COLUMN behavior TEXT;
        CREATE TABLE app_report_vault_cleanup (
            source TEXT NOT NULL,
            account TEXT NOT NULL,
            PRIMARY KEY (source, account)
        ) WITHOUT ROWID;
        """;

    internal const string Sql = """
        CREATE TABLE IF NOT EXISTS app_report_bindings (
            source TEXT PRIMARY KEY,
            identity TEXT NOT NULL,
            epoch TEXT NOT NULL,
            package TEXT NOT NULL CHECK(package = 'com.finnvek.knittools'),
            configuration TEXT NOT NULL,
            connected INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS app_report_parts (
            source TEXT NOT NULL,
            binding TEXT NOT NULL,
            report TEXT NOT NULL,
            scope TEXT NOT NULL,
            active TEXT,
            staging TEXT,
            cursor TEXT,
            outcome TEXT NOT NULL,
            attempted TEXT NOT NULL,
            succeeded TEXT,
            from_day TEXT,
            through_day TEXT,
            revision TEXT,
            message TEXT,
            PRIMARY KEY (source, binding, report, scope)
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS app_report_rows (
            source TEXT NOT NULL,
            binding TEXT NOT NULL,
            report TEXT NOT NULL,
            scope TEXT NOT NULL,
            generation TEXT NOT NULL,
            row_id TEXT NOT NULL,
            day TEXT,
            timestamp TEXT,
            title TEXT NOT NULL,
            dimension TEXT,
            subject TEXT,
            version TEXT,
            build TEXT,
            verification INTEGER NOT NULL DEFAULT 0,
            metric TEXT,
            amount TEXT,
            denominator INTEGER,
            unit TEXT,
            details TEXT NOT NULL,
            PRIMARY KEY (source, binding, report, scope, generation, row_id),
            FOREIGN KEY (source, binding, report, scope) REFERENCES app_report_parts(source, binding, report, scope) ON DELETE CASCADE
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS app_report_rows_date
            ON app_report_rows(source, binding, report, day DESC, scope DESC, row_id DESC);
        CREATE INDEX IF NOT EXISTS app_report_rows_identity
            ON app_report_rows(source, binding, report, row_id, scope, generation);
        CREATE TABLE IF NOT EXISTS app_report_revisions (
            source TEXT NOT NULL,
            binding TEXT NOT NULL,
            report TEXT NOT NULL,
            scope TEXT NOT NULL,
            content_hash TEXT NOT NULL,
            PRIMARY KEY (source, binding, report, scope, content_hash),
            FOREIGN KEY (source, binding, report, scope) REFERENCES app_report_parts(source, binding, report, scope) ON DELETE CASCADE
        ) WITHOUT ROWID;
        """;
}
