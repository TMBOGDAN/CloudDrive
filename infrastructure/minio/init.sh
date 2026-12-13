#!/bin/sh
set -eu
mc alias set local http://minio:9000 "$MINIO_ROOT_USER" "$MINIO_ROOT_PASSWORD"
mc mb --ignore-existing local/clouddrive
mc anonymous set none local/clouddrive
mc admin user add local "$STORAGE_ACCESS_KEY" "$STORAGE_SECRET_KEY"
mc admin policy create local clouddrive-app /policy.json
mc admin policy attach local clouddrive-app --user "$STORAGE_ACCESS_KEY"
mc ilm rule add --abort-incomplete-multipart-upload-days 2 local/clouddrive || true
