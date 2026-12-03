using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ticketing_platform.Data.Migrations
{
    /// <summary>
    /// Row-level security on the private tables of a logged-in user: <c>bookings</c>, <c>booking_items</c> and
    /// <c>payments</c>. The public tables (events, venues, tickets) stay without it. The API switches every connection to
    /// the role <c>ticketing_app</c> and sets who is calling (<c>RowLevelSecurityInterceptor</c>); the owner that runs
    /// migrations keeps skipping RLS (no <c>FORCE</c>). See Docs/rate-limit-e-rls.md.
    /// </summary>
    public partial class EnableRowLevelSecurity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Roles belong to the whole cluster, so another database may have created it already.
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'ticketing_app') THEN
                        CREATE ROLE ticketing_app NOLOGIN;
                    END IF;
                END
                $$;

                -- An owner that isn't a superuser (Neon) needs the membership to SET ROLE.
                GRANT ticketing_app TO CURRENT_USER;

                GRANT USAGE ON SCHEMA public TO ticketing_app;
                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO ticketing_app;
                GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO ticketing_app;
                -- Tables created by later migrations get the same grants.
                ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO ticketing_app;
                ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO ticketing_app;
                """);

            // Who is calling, from the connection's settings. Unset means nobody, so the policies deny by default.
            migrationBuilder.Sql(
                """
                CREATE FUNCTION app_user_id() RETURNS uuid LANGUAGE sql STABLE
                    AS $$ SELECT NULLIF(current_setting('app.user_id', true), '')::uuid $$;

                CREATE FUNCTION app_is_admin() RETURNS boolean LANGUAGE sql STABLE
                    AS $$ SELECT coalesce(current_setting('app.is_admin', true), '') = 'on' $$;

                CREATE FUNCTION app_is_system() RETURNS boolean LANGUAGE sql STABLE
                    AS $$ SELECT coalesce(current_setting('app.system', true), '') = 'on' $$;
                """);

            // A booking is seen and changed by its user, admins and the API itself (the payment webhook).
            // Its items and payments follow it: the subquery on bookings is filtered by the bookings policy.
            migrationBuilder.Sql(
                """
                ALTER TABLE bookings ENABLE ROW LEVEL SECURITY;
                CREATE POLICY bookings_owner ON bookings
                    USING (app_is_system() OR app_is_admin() OR user_id = app_user_id())
                    WITH CHECK (app_is_system() OR app_is_admin() OR user_id = app_user_id());

                ALTER TABLE booking_items ENABLE ROW LEVEL SECURITY;
                CREATE POLICY booking_items_owner ON booking_items
                    USING (EXISTS (SELECT 1 FROM bookings b WHERE b.id = booking_id))
                    WITH CHECK (EXISTS (SELECT 1 FROM bookings b WHERE b.id = booking_id));

                ALTER TABLE payments ENABLE ROW LEVEL SECURITY;
                CREATE POLICY payments_owner ON payments
                    USING (EXISTS (SELECT 1 FROM bookings b WHERE b.id = booking_id))
                    WITH CHECK (EXISTS (SELECT 1 FROM bookings b WHERE b.id = booking_id));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The role itself stays: it belongs to the cluster and other databases may use it.
            migrationBuilder.Sql(
                """
                DROP POLICY payments_owner ON payments;
                ALTER TABLE payments DISABLE ROW LEVEL SECURITY;
                DROP POLICY booking_items_owner ON booking_items;
                ALTER TABLE booking_items DISABLE ROW LEVEL SECURITY;
                DROP POLICY bookings_owner ON bookings;
                ALTER TABLE bookings DISABLE ROW LEVEL SECURITY;

                DROP FUNCTION app_user_id();
                DROP FUNCTION app_is_admin();
                DROP FUNCTION app_is_system();

                ALTER DEFAULT PRIVILEGES IN SCHEMA public REVOKE SELECT, INSERT, UPDATE, DELETE ON TABLES FROM ticketing_app;
                ALTER DEFAULT PRIVILEGES IN SCHEMA public REVOKE USAGE, SELECT ON SEQUENCES FROM ticketing_app;
                REVOKE ALL ON ALL TABLES IN SCHEMA public FROM ticketing_app;
                REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM ticketing_app;
                REVOKE USAGE ON SCHEMA public FROM ticketing_app;
                """);
        }
    }
}
