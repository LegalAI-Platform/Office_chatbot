#!/bin/sh
# DECISIONS v1.117 (the owner, of Chatwoot's «حل المحادثة»: «خليه ليه اسم معبر، مثلا رجوع لحازم … عشان اللي عندي يعرف يتعامل
# بالكلام ده»): Chatwoot's Arabic label for Resolve reads «🤖 رجّع لحازم», the name of the macro that does the same, wherever
# those words are the whole label (the conversation's button, its menu, its window). Resolving still hands the client back to
# Hazem (T-24, B-12); only the words change. The label «السماح بالرسائل بعد حل المحادثة» of Chatwoot's settings is left as it is.
#
# The words live in Chatwoot's built files (/app/public/vite/assets, one bundle in v4.19.1), not in a setting, so they are
# changed each time the container starts. A Chatwoot whose files no longer hold them changes nothing. This never stands in the
# way of Chatwoot's start. /tmp/office-labels holds how many built files now read «🤖 رجّع لحازم» (the healthcheck reads it:
# 0 means Chatwoot's words changed). Then Chatwoot's own entrypoint, with the service's command.
for f in $(grep -rlF '"حل المحادثة"' /app/public 2>/dev/null); do
  sed -i 's/"حل المحادثة"/"🤖 رجّع لحازم"/g' "$f" 2>/dev/null || echo "labels: could not change $f" >&2
done
grep -rlF '"🤖 رجّع لحازم"' /app/public 2>/dev/null | wc -l > /tmp/office-labels 2>/dev/null || true
exec docker/entrypoints/rails.sh "$@"
