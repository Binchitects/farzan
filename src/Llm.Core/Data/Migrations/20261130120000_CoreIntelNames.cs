// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Llm.Core.Data.Migrations
{
    /// <summary>
    /// The code-intelligence service is Core Intel from 8.4, core-intel inside: its chat tool id, its permissions
    /// core-intel.* and settings.core-intel, its role core-intel-admin, its settings CoreIntelIndex:* and CoreIntel:*.
    /// Stored under the new names from here on; Down puts back 8.0 to 8.3's code-intel.
    /// </summary>
    public partial class CoreIntelNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(""""
UPDATE conversations SET "Tools" = array_replace("Tools", 'code-intel', 'core-intel') WHERE 'code-intel' = ANY("Tools");
UPDATE projects SET "Tools" = array_replace("Tools", 'code-intel', 'core-intel') WHERE 'code-intel' = ANY("Tools");
UPDATE automation_templates SET "Tools" = array_replace("Tools", 'code-intel', 'core-intel') WHERE 'code-intel' = ANY("Tools");
UPDATE toolsets SET "Tools" = array_replace("Tools", 'code-intel', 'core-intel') WHERE 'code-intel' = ANY("Tools");
UPDATE tool_settings SET "ToolId" = 'core-intel' WHERE "ToolId" = 'code-intel';
UPDATE tool_group_settings SET "ToolId" = 'core-intel' WHERE "ToolId" = 'code-intel';
UPDATE person_credentials SET "ToolId" = 'core-intel' WHERE "ToolId" = 'code-intel';
UPDATE tool_calls SET "ToolId" = 'core-intel' WHERE "ToolId" = 'code-intel';
UPDATE access_rules SET "Resource" = 'core-intel' WHERE "ResourceKind" = 'tool' AND "Resource" = 'code-intel';
UPDATE access_requests SET "Resource" = 'core-intel' WHERE "ResourceKind" = 'tool' AND "Resource" = 'code-intel';
UPDATE storage_samples SET "Key" = 'core-intel' WHERE "Key" = 'code-intel';
UPDATE workflows SET "Flow" = replace("Flow", '"code-intel"', '"core-intel"') WHERE "Flow" LIKE '%"code-intel"%';
UPDATE workflow_runs SET "Flow" = replace("Flow", '"code-intel"', '"core-intel"') WHERE "Flow" LIKE '%"code-intel"%';
UPDATE access_roles SET "Permissions" = ARRAY(
    SELECT CASE WHEN p LIKE 'code-intel.%' THEN 'core-intel.' || substr(p, 12) WHEN p = 'settings.code-intel' THEN 'settings.core-intel' ELSE p END
    FROM unnest("Permissions") WITH ORDINALITY AS u(p, n) ORDER BY n)
  WHERE EXISTS (SELECT 1 FROM unnest("Permissions") p WHERE p LIKE 'code-intel.%' OR p = 'settings.code-intel');
UPDATE settings SET "key" = replace("key", 'config:CodeIntelIndex:', 'config:CoreIntelIndex:') WHERE "key" LIKE 'config:CodeIntelIndex:%';
UPDATE settings SET "key" = replace("key", 'config:CodeIntel:', 'config:CoreIntel:') WHERE "key" LIKE 'config:CodeIntel:%';
UPDATE access_roles SET "Key" = 'core-intel-admin' WHERE "Key" = 'code-intel-admin' AND "BuiltIn";
"""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(""""
UPDATE conversations SET "Tools" = array_replace("Tools", 'core-intel', 'code-intel') WHERE 'core-intel' = ANY("Tools");
UPDATE projects SET "Tools" = array_replace("Tools", 'core-intel', 'code-intel') WHERE 'core-intel' = ANY("Tools");
UPDATE automation_templates SET "Tools" = array_replace("Tools", 'core-intel', 'code-intel') WHERE 'core-intel' = ANY("Tools");
UPDATE toolsets SET "Tools" = array_replace("Tools", 'core-intel', 'code-intel') WHERE 'core-intel' = ANY("Tools");
UPDATE tool_settings SET "ToolId" = 'code-intel' WHERE "ToolId" = 'core-intel';
UPDATE tool_group_settings SET "ToolId" = 'code-intel' WHERE "ToolId" = 'core-intel';
UPDATE person_credentials SET "ToolId" = 'code-intel' WHERE "ToolId" = 'core-intel';
UPDATE tool_calls SET "ToolId" = 'code-intel' WHERE "ToolId" = 'core-intel';
UPDATE access_rules SET "Resource" = 'code-intel' WHERE "ResourceKind" = 'tool' AND "Resource" = 'core-intel';
UPDATE access_requests SET "Resource" = 'code-intel' WHERE "ResourceKind" = 'tool' AND "Resource" = 'core-intel';
UPDATE storage_samples SET "Key" = 'code-intel' WHERE "Key" = 'core-intel';
UPDATE workflows SET "Flow" = replace("Flow", '"core-intel"', '"code-intel"') WHERE "Flow" LIKE '%"core-intel"%';
UPDATE workflow_runs SET "Flow" = replace("Flow", '"core-intel"', '"code-intel"') WHERE "Flow" LIKE '%"core-intel"%';
UPDATE access_roles SET "Permissions" = ARRAY(
    SELECT CASE WHEN p LIKE 'core-intel.%' THEN 'code-intel.' || substr(p, 12) WHEN p = 'settings.core-intel' THEN 'settings.code-intel' ELSE p END
    FROM unnest("Permissions") WITH ORDINALITY AS u(p, n) ORDER BY n)
  WHERE EXISTS (SELECT 1 FROM unnest("Permissions") p WHERE p LIKE 'core-intel.%' OR p = 'settings.core-intel');
UPDATE settings SET "key" = replace("key", 'config:CoreIntelIndex:', 'config:CodeIntelIndex:') WHERE "key" LIKE 'config:CoreIntelIndex:%';
UPDATE settings SET "key" = replace("key", 'config:CoreIntel:', 'config:CodeIntel:') WHERE "key" LIKE 'config:CoreIntel:%';
UPDATE access_roles SET "Key" = 'code-intel-admin' WHERE "Key" = 'core-intel-admin' AND "BuiltIn";
"""");
        }
    }
}
