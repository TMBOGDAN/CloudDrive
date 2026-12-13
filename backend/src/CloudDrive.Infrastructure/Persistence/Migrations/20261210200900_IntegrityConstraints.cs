using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CloudDrive.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261210200900_IntegrityConstraints")]
public sealed class IntegrityConstraints : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE versions ADD CONSTRAINT uq_version_file_id UNIQUE ("FileId", "Id");
        ALTER TABLE entries ADD CONSTRAINT fk_current_version FOREIGN KEY ("Id", "CurrentVersionId")
          REFERENCES versions ("FileId", "Id") DEFERRABLE INITIALLY DEFERRED;
        ALTER TABLE entries ADD CONSTRAINT ck_entry_kind CHECK
          (("Kind" = 0 AND "CurrentVersionId" IS NULL) OR ("Kind" = 1 AND "CurrentVersionId" IS NOT NULL));
        ALTER TABLE entries ADD CONSTRAINT ck_parent_self CHECK ("ParentId" IS NULL OR "ParentId" <> "Id");
        ALTER TABLE objects ADD CONSTRAINT fk_object_drive FOREIGN KEY ("DriveId") REFERENCES drives ("Id");
        ALTER TABLE uploads ADD CONSTRAINT fk_upload_drive FOREIGN KEY ("DriveId") REFERENCES drives ("Id");
        ALTER TABLE uploads ADD CONSTRAINT ck_upload_bytes CHECK ("Size" >= 0 AND "PartSize" > 0);
        CREATE FUNCTION check_content_tree() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE p entries; object_drive uuid; file_drive uuid;
        BEGIN
          IF TG_TABLE_NAME = 'entries' THEN
            IF NEW."ParentId" IS NULL AND NEW."Kind" <> 0 THEN RAISE EXCEPTION 'Root must be a folder'; END IF;
            IF NEW."ParentId" IS NOT NULL THEN
              SELECT * INTO p FROM entries WHERE "Id" = NEW."ParentId";
              IF p."Kind" <> 0 OR p."DriveId" <> NEW."DriveId" THEN RAISE EXCEPTION 'Invalid parent'; END IF;
            END IF;
          ELSE
            SELECT "DriveId" INTO object_drive FROM objects WHERE "Id" = NEW."ObjectId";
            SELECT "DriveId" INTO file_drive FROM entries WHERE "Id" = NEW."FileId" AND "Kind" = 1;
            IF file_drive IS NULL OR object_drive <> file_drive THEN RAISE EXCEPTION 'Version object belongs to a different drive'; END IF;
          END IF;
          RETURN NEW;
        END $$;
        CREATE CONSTRAINT TRIGGER entry_tree_check AFTER INSERT OR UPDATE ON entries DEFERRABLE INITIALLY DEFERRED
          FOR EACH ROW EXECUTE FUNCTION check_content_tree();
        CREATE CONSTRAINT TRIGGER version_drive_check AFTER INSERT OR UPDATE ON versions DEFERRABLE INITIALLY DEFERRED
          FOR EACH ROW EXECUTE FUNCTION check_content_tree();
        """);
    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TRIGGER version_drive_check ON versions; DROP TRIGGER entry_tree_check ON entries; DROP FUNCTION check_content_tree();
        ALTER TABLE entries DROP CONSTRAINT fk_current_version, DROP CONSTRAINT ck_entry_kind, DROP CONSTRAINT ck_parent_self;
        ALTER TABLE versions DROP CONSTRAINT uq_version_file_id;
        ALTER TABLE objects DROP CONSTRAINT fk_object_drive;
        ALTER TABLE uploads DROP CONSTRAINT fk_upload_drive, DROP CONSTRAINT ck_upload_bytes;
        """);
}
