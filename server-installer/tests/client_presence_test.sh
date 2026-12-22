#!/usr/bin/env bash
set -Eeuo pipefail
export LC_ALL=C.UTF-8

installer="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/install.sh"
# Load only the read-only list renderer, without running installer entrypoints.
source <(sed -n '/^menu_client_list() {/,/^}/p' "$installer")
admin_request() { [[ "$2" == list ]]; }

ADMIN_RESPONSE='{"passwords":[{"label":"Phone","password":"PRIVATE_FIXTURE_PASSWORD","status":"active","connection_state":"online"},{"label":"Laptop","status":"active","connection_state":"offline","device_last_seen":1700000000},{"label":"Old server","status":"active","device_last_seen":1700000000}]}'
output="$(menu_client_list fixture-main-password)"
[[ "$output" == *'● Онлайн'* ]]
[[ "$output" == *'○ Офлайн'* ]]
[[ "$output" == *'Статус связи недоступен'* ]]
[[ "$output" == *'последняя связь:'* ]]
[[ "$output" != *PRIVATE_FIXTURE_PASSWORD* ]]
[[ "$output" != *fixture-main-password* ]]

ADMIN_RESPONSE='{"passwords":[{"label":"Legacy","status":"active"}]}'
output="$(menu_client_list fixture-main-password)"
[[ "$output" == *'Статус связи недоступен'* ]]
[[ "$output" != *Онлайн* && "$output" != *Офлайн* ]]
printf 'ok - live, offline and legacy client presence; passwords remain hidden\n'
