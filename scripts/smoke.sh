#!/usr/bin/env bash
# End-to-end check against a running stack: docker compose up --build, then ./scripts/smoke.sh
set -euo pipefail
API="${API:-http://localhost:5100}"

post() { curl --silent --show-error -H 'content-type: application/json' "$@"; }
field() { sed -n "s/.*\"$1\":\"\([^\"]*\)\".*/\1/p"; }
check() { if [[ "$2" == *"$3"* ]]; then echo "PASS $1"; else echo "FAIL $1: $2"; exit 1; fi; }

check "health" "$(post "$API/health")" '"healthy"'
check "biller list" "$(post "$API/api/billers")" 'ELECTROCO'

account="$(post "$API/api/accounts" -d "{\"fullName\":\"Smoke Test\",\"phoneNumber\":\"+20$(date +%s)$RANDOM\"}")"
user="$(echo "$account" | field userId)"
wallet="$(echo "$account" | field walletId)"
check "create account" "$account" 'BASIC'
check "top up" "$(post "$API/api/wallets/$wallet/top-ups" -d '{"amount":400,"method":"SIMULATED_CARD"}')" 'TOP_UP'

body="{\"customerId\":\"$user\",\"serviceId\":\"20000000-0000-0000-0000-000000000001\",\"amount\":350,\"inputs\":{\"meterNumber\":\"12345\"}}"
first="$(post "$API/api/payments" -H 'Idempotency-Key: smoke-1' -d "$body")"
check "pay holds the money" "$first" 'FUNDS_HELD'
again="$(post "$API/api/payments" -H 'Idempotency-Key: smoke-1' -d "$body")"
check "repeat returns same payment" "$again" "$(echo "$first" | field paymentId)"
check "second payment rejected" "$(post "$API/api/payments" -H 'Idempotency-Key: smoke-2' -d "$body")" 'insufficient funds'
check "balance" "$(post "$API/api/wallets/$wallet")" '"availableBalance":47.5'
