#!/usr/bin/env bash
# End-to-end check of a running stack (docker compose up --build, with .env created from .env.example).
# Uses the current API only: public registration and login, a bearer token on every other call, the real service ids,
# the inquiry-then-pay flow (D-16: the payment equals the inquired bill), idempotency, insufficient funds and a refused
# payment whose hold is released. Needs only bash, curl, sed and awk.
#
#   ./scripts/smoke.sh                 # API defaults to http://localhost:5100
#   API=http://host:5100 ./scripts/smoke.sh
set -euo pipefail
API="${API:-http://localhost:5100}"
ELECTRICITY="00000000-0000-0000-0002-000000000001"
WATER="00000000-0000-0000-0002-000000000002"

STATUS=""; BODY=""
# call METHOD PATH [bearer-token] [json-body] [idempotency-key]  ->  sets STATUS and BODY
call() {
  local method="$1" path="$2" token="${3:-}" data="${4:-}" key="${5:-}" args=()
  [[ -n "$token" ]] && args+=(-H "Authorization: Bearer $token")
  [[ -n "$key" ]] && args+=(-H "Idempotency-Key: $key")
  [[ -n "$data" ]] && args+=(-H 'content-type: application/json' -d "$data")
  local out; out="$(curl --silent --show-error --max-time 60 -X "$method" -w $'\n%{http_code}' "${args[@]}" "$API$path")"
  STATUS="${out##*$'\n'}"; BODY="${out%$'\n'*}"
}
str() { sed -n "s/.*\"$1\":\"\([^\"]*\)\".*/\1/p" <<<"$BODY" | head -1; }
num() { sed -n "s/.*\"$1\":\(-\{0,1\}[0-9.]*\).*/\1/p" <<<"$BODY" | head -1; }
ok()   { echo "PASS $1"; }
fail() { echo "FAIL $1 (HTTP $STATUS): $BODY"; exit 1; }
expect_status() { [[ "$STATUS" == "$2" ]] && ok "$1" || fail "$1: expected HTTP $2"; }
expect_text()   { [[ "$BODY" == *"$2"* ]] && ok "$1" || fail "$1: expected text '$2'"; }
expect_num()    { awk -v a="$2" -v b="$3" 'BEGIN{exit !(a+0==b+0)}' && ok "$1 ($2)" || { echo "FAIL $1: got '$2', expected $3"; exit 1; }; }

call GET /health;       expect_status "health" 200; expect_text "health body" '"healthy"'
call GET /api/billers;  expect_status "biller list is public" 200; expect_text "ElectroCo is listed" 'ELECTROCO'

email="smoke-$(date +%s)-$RANDOM@example.com"; password="Customer-pass-1"
call POST /api/auth/register "" "{\"email\":\"$email\",\"password\":\"$password\",\"fullName\":\"Smoke Test\"}"
expect_status "register" 201; user="$(str userId)"; wallet="$(str walletId)"; expect_text "new customers are BASIC" 'BASIC'

call POST /api/auth/login "" "{\"email\":\"$email\",\"password\":\"$password\"}"
expect_status "login" 200; token="$(str accessToken)"; [[ -n "$token" ]] || fail "login returned no accessToken"

call GET "/api/wallets/$wallet";  expect_status "wallet without a token is refused" 401
call POST /api/payments "" '{}';  expect_status "payment without a token is refused" 401

call POST "/api/wallets/$wallet/top-ups" "$token" '{"amount":1000,"method":"SIMULATED_CARD"}'
expect_status "top up 1000" 200; expect_text "top-up is a ledger entry" 'TOP_UP'

inputs='{"meter_number":"123456"}'
call POST /api/bills/inquiry "$token" "{\"serviceId\":\"$ELECTRICITY\",\"inputs\":$inputs}"
expect_status "inquiry" 200; expect_num "bill amount" "$(num amount)" 350; expect_num "fee" "$(num fee)" 2.5; expect_num "total" "$(num total)" 352.5

# D-16: ElectroCo and AquaCo payments must equal the inquired bill; nothing is charged on a mismatch.
call POST /api/payments "$token" "{\"serviceId\":\"$ELECTRICITY\",\"amount\":100,\"inputs\":$inputs}" "smoke-mismatch"
expect_status "payment below the bill is rejected (D-16)" 422; expect_text "mismatch names the bill" '350.00'
call GET "/api/wallets/$wallet" "$token"; expect_num "mismatch moved no money" "$(num availableBalance)" 1000

pay="{\"serviceId\":\"$ELECTRICITY\",\"amount\":350,\"inputs\":$inputs}"
call POST /api/payments "$token" "$pay" "smoke-1"
expect_status "pay the bill" 201; expect_text "ElectroCo confirms" '"status":"COMPLETED"'; first_id="$(str id)"
call POST /api/payments "$token" "$pay" "smoke-1"
expect_status "repeat with the same key is not a new payment" 200; [[ "$(str id)" == "$first_id" ]] && ok "repeat returns the same payment" || fail "repeat returned another payment"
call GET "/api/wallets/$wallet" "$token"
expect_num "available after one payment (1000 - 350 - 2.50)" "$(num availableBalance)" 647.5; expect_num "nothing is held" "$(num heldBalance)" 0

call POST /api/payments "$token" "$pay" "smoke-2";  expect_text "second payment completes" '"status":"COMPLETED"'
call POST /api/payments "$token" "$pay" "smoke-3";  expect_text "third payment: not enough money" 'Insufficient funds'
call GET "/api/wallets/$wallet" "$token";            expect_num "rejected payment moved no money" "$(num availableBalance)" 295

# A refused payment: AquaCo refuses an account ending in 000, the hold is released and the money is back.
call POST "/api/wallets/$wallet/top-ups" "$token" '{"amount":500,"method":"SIMULATED_CARD"}'; expect_status "top up 500" 200
call POST /api/payments "$token" "{\"serviceId\":\"$WATER\",\"amount\":350,\"inputs\":{\"account_number\":\"123000\"}}" "smoke-refused"
expect_text "AquaCo refusal ends REFUNDED" '"status":"REFUNDED"'; expect_text "customer sees the reason" 'AquaCo'
call GET "/api/wallets/$wallet" "$token"
expect_num "available after the refund" "$(num availableBalance)" 795; expect_num "hold released" "$(num heldBalance)" 0

call POST /api/auth/logout "$token"; expect_status "logout" 204
echo "All smoke checks passed."
