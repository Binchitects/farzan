using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class BuiltInGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BuiltIn",
                table: "groups",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_groups_BuiltIn",
                table: "groups",
                column: "BuiltIn",
                unique: true,
                filter: "\"BuiltIn\" IS NOT NULL");

            // The groups Arena keeps: one a kind, a group of the same name taken over (its members kept). Guests is where new
            // people go, unless the company already has a default group; people in no app group join it now.
            migrationBuilder.Sql("""
                WITH wanted(key, name, description) AS (VALUES
                  ('administrators', 'Administrators', 'Everyone who is an Owner. Kept by Arena.'),
                  ('windows', 'Windows', 'People whose account is an Active Directory one: directory sign-in against Active Directory, or company sign-in from Entra ID or AD FS. Kept by Arena.'),
                  ('directory', 'Directory', 'People who sign in with the company directory (LDAP). Kept by Arena.'),
                  ('company-sign-in', 'Company sign-in', 'People who sign in with the company''s identity provider (OIDC or SAML), or made by its SCIM. Kept by Arena.'),
                  ('local', 'Local accounts', 'People with a password kept here. Kept by Arena.'),
                  ('api-users', 'API users', 'People with an API key in use. Kept by Arena.'),
                  ('guests', 'Guests', 'Where new people go, unless other groups are chosen for them (Admin → Access → Groups). Its members are chosen here.'))
                UPDATE groups g SET "BuiltIn" = w.key FROM wanted w WHERE g."Name" = w.name AND g."BuiltIn" IS NULL AND g."Directory" IS NULL AND NOT g."Scim";
                """);
            migrationBuilder.Sql("""
                WITH wanted(key, name, description) AS (VALUES
                  ('administrators', 'Administrators', 'Everyone who is an Owner. Kept by Arena.'),
                  ('windows', 'Windows', 'People whose account is an Active Directory one: directory sign-in against Active Directory, or company sign-in from Entra ID or AD FS. Kept by Arena.'),
                  ('directory', 'Directory', 'People who sign in with the company directory (LDAP). Kept by Arena.'),
                  ('company-sign-in', 'Company sign-in', 'People who sign in with the company''s identity provider (OIDC or SAML), or made by its SCIM. Kept by Arena.'),
                  ('local', 'Local accounts', 'People with a password kept here. Kept by Arena.'),
                  ('api-users', 'API users', 'People with an API key in use. Kept by Arena.'),
                  ('guests', 'Guests', 'Where new people go, unless other groups are chosen for them (Admin → Access → Groups). Its members are chosen here.'))
                INSERT INTO groups ("Id", "Name", "Description", "BuiltIn", "CreatedAt", "CreditPerMember", "JoinsNewPeople", "Priority", "RequireTwoFactor", "Scim")
                SELECT gen_random_uuid(), CASE WHEN EXISTS (SELECT 1 FROM groups x WHERE x."Name" = w.name) THEN w.name || ' (Arena)' ELSE w.name END, w.description, w.key,
                       now(), false, false, 0, false, false
                FROM wanted w WHERE NOT EXISTS (SELECT 1 FROM groups g WHERE g."BuiltIn" = w.key);
                """);
            migrationBuilder.Sql("""
                UPDATE groups SET "JoinsNewPeople" = true
                WHERE "BuiltIn" = 'guests' AND NOT EXISTS (SELECT 1 FROM groups g WHERE g."JoinsNewPeople" AND g."BuiltIn" IS DISTINCT FROM 'guests');
                INSERT INTO group_members ("GroupId", "UserId", "AddedAt")
                SELECT g."Id", u."Id", now() FROM groups g CROSS JOIN "AspNetUsers" u
                WHERE g."BuiltIn" = 'guests'
                  AND NOT EXISTS (SELECT 1 FROM group_members m JOIN groups a ON a."Id" = m."GroupId" WHERE m."UserId" = u."Id" AND a."Directory" IS NULL AND NOT a."Scim" AND a."BuiltIn" IS NULL)
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DELETE FROM groups WHERE "BuiltIn" IS NOT NULL AND "Description" LIKE '%Kept by Arena.' OR ("BuiltIn" = 'guests' AND "Description" LIKE 'Where new people go%');""");
            migrationBuilder.DropIndex(
                name: "IX_groups_BuiltIn",
                table: "groups");

            migrationBuilder.DropColumn(
                name: "BuiltIn",
                table: "groups");
        }
    }
}
