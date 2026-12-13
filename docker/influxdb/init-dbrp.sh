#!/bin/sh
set -eu

ORG="${DOCKER_INFLUXDB_INIT_ORG:-dotnet}"
BUCKET="${DOCKER_INFLUXDB_INIT_BUCKET:-sensordata}"
TOKEN="${DOCKER_INFLUXDB_INIT_ADMIN_TOKEN:-}"

BUCKET_ID=$(influx bucket list --org "$ORG" --name "$BUCKET" --token "$TOKEN" --hide-headers | awk '{print $1}')

if [ -z "$BUCKET_ID" ]; then
  echo "ERROR: Could not resolve bucket ID for org='$ORG', bucket='$BUCKET'" >&2
  exit 1
fi

if influx v1 dbrp list --org "$ORG" --db "$BUCKET" --rp autogen --token "$TOKEN" --hide-headers | grep -q "$BUCKET_ID"; then
  echo "DBRP mapping for db='$BUCKET' rp='autogen' -> bucket='$BUCKET_ID' already exists."
else
  influx v1 dbrp create \
    --org "$ORG" \
    --db "$BUCKET" \
    --rp autogen \
    --bucket-id "$BUCKET_ID" \
    --default \
    --token "$TOKEN"
  echo "Created DBRP mapping: db='$BUCKET', rp='autogen' -> bucket='$BUCKET' ($BUCKET_ID)"
fi
