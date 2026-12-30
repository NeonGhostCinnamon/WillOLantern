# Posts the grouped 1.0.5 notes as the bot, then deletes the earlier 1.0.5 post. Nothing is deleted unless the
# new one went through.
set -euo pipefail

API="https://discord.com/api/v10"
export CHANNEL=changelog-lantern
export TITLE="Will-o-Lantern v1.0.5"

bot() {
  curl -sS --fail-with-body --retry 3 -H "Authorization: Bot $BOT_TOKEN" -H "User-Agent: DiscordBot (release-post, 1.0)" "$@"
}

id=""
for guild in $(bot "$API/users/@me/guilds" | jq -r '.[].id' | tr -d '\r'); do
  id=$(bot "$API/guilds/$guild/channels" | jq -r --arg n "$CHANNEL" '[.[] | select(.type == 0 or .type == 5) | select(.name | endswith($n))][0].id // empty' | tr -d '\r')
  if [ -n "$id" ]; then break; fi
done
if [ -z "$id" ]; then echo "The bot can't find the channel."; exit 1; fi

old=$(bot "$API/channels/$id/messages?limit=50" | jq -r --arg t "$TITLE" '.[] | select(.embeds[0].title == $t) | .id' | tr -d '\r')
if [ -z "$old" ]; then echo "No earlier post found, so nothing is changed."; exit 1; fi

export BOT_ONLY=yes
export LINK="https://github.com/NeonGhostCinnamon/WillOLantern/releases/tag/v1.0.5"
TEXT=$(tr -d '\r' < .github/repost-105.md)
export TEXT
tr -d '\r' < .github/discord-post.sh | bash

for message in $old; do
  bot -X DELETE "$API/channels/$id/messages/$message" > /dev/null
  echo "Deleted the earlier post."
done
