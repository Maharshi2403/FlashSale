#!/bin/sh
set -eu

BASE_URL=${BASE_URL:-http://localhost:5072}
REQUEST_COUNT=${REQUEST_COUNT:-100000}
CONCURRENCY=${CONCURRENCY:-100000}
PRODUCT_ID=${PRODUCT_ID:-1}
QUANTITY=${QUANTITY:-1}
PRICE=${PRICE:-400}

results_file=$(mktemp)
trap 'rm -f "$results_file"' EXIT HUP INT TERM

printf 'Sending %s order requests to %s/api/orders (concurrency: %s)\n' \
    "$REQUEST_COUNT" "$BASE_URL" "$CONCURRENCY"

seq 1 "$REQUEST_COUNT" | xargs -P "$CONCURRENCY" -I '{}' sh -c '
    request_id=$1
    curl --silent --show-error --max-time 30 \
        --output /dev/null \
        --write-out "%{http_code}\n" \
        --request POST "$2/api/orders" \
        --header "Content-Type: application/json" \
        --data "{\"userId\":\"load-test-${request_id}\",\"productId\":$3,\"quantity\":$4,\"price\":$5}" || true
' _ '{}' "$BASE_URL" "$PRODUCT_ID" "$QUANTITY" "$PRICE" > "$results_file"

printf '\nHTTP status summary:\n'
sort "$results_file" | uniq -c | sort -nr

accepted_count=$(awk '$1 == "202" { count++ } END { print count + 0 }' "$results_file")
printf '\nAccepted (HTTP 202): %s/%s\n' "$accepted_count" "$REQUEST_COUNT"

if [ "$accepted_count" -ne "$REQUEST_COUNT" ]; then
    exit 1
fi