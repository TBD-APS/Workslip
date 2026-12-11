#!/usr/bin/env bash
# Sourced by the existing disposable SQL/API runners, never production startup.
start_workslip_customer_fixture() {
  local token="$1" native_organization environment_file
  native_organization=$(curl --fail --silent --show-error --header "Authorization: Bearer ${token}" "${API_URL}/api/auth/me" |
    node -e 'let s="";process.stdin.on("data",x=>s+=x);process.stdin.on("end",()=>{const a=JSON.parse(s);if(!/^[a-f0-9-]{36}$/.test(a.organizationId??""))process.exit(1);process.stdout.write(a.organizationId);});')
  WORKSLIP_CUSTOMER_FIXTURE_DIRECTORY=$(mktemp -d)
  environment_file="${WORKSLIP_CUSTOMER_FIXTURE_DIRECTORY}/synthetic.env"
  node "${REPO_ROOT}/tools/boney/authy-runtime-fixture.mjs" "$native_organization" "$environment_file" >/dev/null 2>&1 &
  WORKSLIP_CUSTOMER_FIXTURE_PID=$!
  for _ in $(seq 1 60); do
    [[ -f "$environment_file" ]] && break
    kill -0 "$WORKSLIP_CUSTOMER_FIXTURE_PID" >/dev/null 2>&1 || { echo 'Synthetic customer protocol did not start.' >&2; return 1; }
    sleep 0.1
  done
  [[ -f "$environment_file" ]] || { echo 'Synthetic customer protocol did not become ready.' >&2; return 1; }
  # Generated only by the checked-in fixture; values are shell-quoted and contain
  # the synthetic registration and protected key path, never key/token material.
  source "$environment_file"
  kill "$BACKEND_PID"
  wait "$BACKEND_PID" >/dev/null 2>&1 || true
  BACKEND_PID=''
  nohup dotnet run --project "$API_PROJECT" --no-launch-profile --no-restore >"${BACKEND_LOG}" 2>&1 &
  BACKEND_PID=$!
  for _ in $(seq 1 120); do
    if curl --fail --silent "${API_URL}/health" >/dev/null; then
      echo 'Development API ready with the original SDK and explicit synthetic customer connection.'
      return 0
    fi
    kill -0 "$BACKEND_PID" >/dev/null 2>&1 || { echo 'API did not restart with the synthetic customer connection.' >&2; return 1; }
    sleep 1
  done
  echo 'API restart timed out.' >&2
  return 1
}

stop_workslip_customer_fixture() {
  if [[ -n "${WORKSLIP_CUSTOMER_FIXTURE_PID:-}" ]]; then
    kill "$WORKSLIP_CUSTOMER_FIXTURE_PID" >/dev/null 2>&1 || true
    wait "$WORKSLIP_CUSTOMER_FIXTURE_PID" >/dev/null 2>&1 || true
  fi
  if [[ -n "${WORKSLIP_CUSTOMER_FIXTURE_DIRECTORY:-}" ]]; then
    rm -rf -- "$WORKSLIP_CUSTOMER_FIXTURE_DIRECTORY"
  fi
}

# Starts the synthetic loopback Authy for the "Log ind med Authy" journey and
# exports AuthyLogin__* for the next API start. The caller restarts the API.
start_workslip_authy_login_fixture() {
  local native_organization="$1" redirect_uri="$2" environment_file
  WORKSLIP_AUTHY_LOGIN_DIRECTORY=$(mktemp -d)
  environment_file="${WORKSLIP_AUTHY_LOGIN_DIRECTORY}/synthetic.env"
  node "${REPO_ROOT}/tools/boney/authy-login-fixture.mjs" "$native_organization" "$redirect_uri" "$environment_file" >/dev/null 2>&1 &
  WORKSLIP_AUTHY_LOGIN_PID=$!
  for _ in $(seq 1 60); do
    [[ -f "$environment_file" ]] && break
    kill -0 "$WORKSLIP_AUTHY_LOGIN_PID" >/dev/null 2>&1 || { echo 'Synthetic Authy login did not start.' >&2; return 1; }
    sleep 0.1
  done
  [[ -f "$environment_file" ]] || { echo 'Synthetic Authy login did not become ready.' >&2; return 1; }
  # Generated only by the checked-in fixture: synthetic ids and a loopback URL.
  source "$environment_file"
}

stop_workslip_authy_login_fixture() {
  if [[ -n "${WORKSLIP_AUTHY_LOGIN_PID:-}" ]]; then
    kill "$WORKSLIP_AUTHY_LOGIN_PID" >/dev/null 2>&1 || true
    wait "$WORKSLIP_AUTHY_LOGIN_PID" >/dev/null 2>&1 || true
    WORKSLIP_AUTHY_LOGIN_PID=''
  fi
  if [[ -n "${WORKSLIP_AUTHY_LOGIN_DIRECTORY:-}" ]]; then
    rm -rf -- "$WORKSLIP_AUTHY_LOGIN_DIRECTORY"
    WORKSLIP_AUTHY_LOGIN_DIRECTORY=''
  fi
  unset AuthyLogin__ClientId AuthyLogin__RedirectUri AuthyLogin__Authority \
    AuthyLogin__Organizations__0__AuthyOrganizationId AuthyLogin__Organizations__0__WorkslipOrganizationId \
    WORKSLIP_AUTHY_LOGIN_UX WORKSLIP_AUTHY_LOGIN_SUBJECT
}
