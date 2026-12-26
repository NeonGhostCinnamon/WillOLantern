# Posts one embed to a Discord channel. Uses the Will-O-Helper bot (DISCORD_BOT_TOKEN), which finds the
# channel by name, and falls back to the channel's webhook (DISCORD_WEBHOOK) when there is no token or the
# bot's post fails.
# Needs: CHANNEL, TITLE, TEXT. Optional: LINK.
set -euo pipefail

API="https://discord.com/api/v10"
FILE="${RUNNER_TEMP:-/tmp}/discord.json"

jq -n --arg t "$TITLE" --arg u "${LINK:-}" --arg d "${TEXT:0:4000}" --arg ts "$(date -u +%Y-%m-%dT%H:%M:%SZ)" \
  '{embeds:[{title:$t,description:$d,color:16743094,timestamp:$ts} + (if $u == "" then {} else {url:$u} end)],allowed_mentions:{parse:[]}}' > "$FILE"

bot() {
  curl -sS --fail-with-body --retry 3 -H "Authorization: Bot $BOT_TOKEN" -H "User-Agent: DiscordBot (release-post, 1.0)" "$@"
}

post_as_bot() {
  local guilds guild found id=""
  guilds=$(bot "$API/users/@me/guilds" | jq -r '.[].id' | tr -d '\r') || return 1
  for guild in $guilds; do
    found=$(bot "$API/guilds/$guild/channels" | jq -r --arg n "$CHANNEL" '[.[] | select(.type == 0 or .type == 5) | select(.name | endswith($n))][0].id // empty' | tr -d '\r') || return 1
    if [ -n "$found" ]; then id="$found"; break; fi
  done
  if [ -z "$id" ]; then echo "The bot can't find a channel called $CHANNEL."; return 1; fi
  bot -X POST "$API/channels/$id/messages" -H "Content-Type: application/json" --data @"$FILE" > /dev/null || return 1
  echo "Posted to #$CHANNEL as the bot."
}

if [ -n "${BOT_TOKEN:-}" ]; then
  if post_as_bot; then exit 0; fi
  echo "The bot couldn't post."
else
  echo "No DISCORD_BOT_TOKEN secret."
fi

# The test turns the fallback off, so it can't pass through the webhook by mistake.
if [ -n "${BOT_ONLY:-}" ]; then exit 1; fi
if [ -z "${WEBHOOK:-}" ]; then echo "No DISCORD_WEBHOOK secret either, so nothing is posted."; exit 1; fi
curl -sS --fail-with-body --retry 3 -X POST "$WEBHOOK" -H "Content-Type: application/json" --data @"$FILE"
echo "Posted through the webhook."
