#!/bin/sh
# Runs the built file where no libssl can be found: every command has to come to its end.
#   tests/built/without-libssl.sh bin/senn
# An empty file under each name comes first where the system looks for libraries, and it takes no other then.
set -u
senn=$(realpath "$1")
work=
# The made-up Docker further down ends by itself when 3 is closed. We send it no signal: its number could be somebody else's by then.
clean() {
    trap '' INT TERM HUP
    exec 3>&-
    wait
    [ -z "$work" ] || rm -rf "$work"
}
trap clean EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
trap 'exit 129' HUP
command -v python3 > /dev/null || { echo 'python3 is missing. The made-up Docker in this test needs it.'; exit 1; }
# Not in /tmp: we save the settings of a second opinion only where nobody else may write.
work=$(mktemp -d "$HOME/senn-without-libssl.XXXXXX")
mkdir "$work/none" "$work/data" "$work/etc" "$work/etc/nginx"
chmod 700 "$work/data"
for name in libssl.so.4 libssl.so.3 libssl.so.1.1; do : > "$work/none/$name"; done
echo 'server { listen 127.0.0.1:8443 ssl; server_name shop.example.org; }' > "$work/etc/nginx/nginx.conf"
failed=0
none="$work/none"
export SENN_HELLO=off # a release asks for a newer version after a week, and nothing in here asks anybody outside

# Set for the visit whose files, Docker and scanner are made up. Only of that one we print what it could not see, and who was asked what.
heard=
tell() {
    echo "$said" | awk '/^#/ { on = /What we could not see/ } on' | sed 's/^/        /'
    for who in Docker scanner; do
        echo "        The made-up $who:"
        [ -s "$work/$who.log" ] || echo '          was asked nothing'
        sed 's/^/          /' "$work/$who.log"
    done
}

# run EXIT-CODE TEXT COMMAND...   TEXT has to be in what it prints.
run() {
    code=$1 text=$2
    shift 2
    said=$(LD_LIBRARY_PATH="$none" "$senn" "$@" 2>&1 3>&-)
    got=$?
    case $said in *"$text"*) found=yes ;; *) found=no ;; esac
    if [ "$got" = "$code" ] && [ $found = yes ]; then
        echo "ok      $got  $1 ${2:-}"
    else
        echo "FAILED  $got instead of $code, or without \"$text\":  $*"
        # What a visit prints is about this machine, so only the end of it, and only when it is no note.
        [ "$got" -lt 128 ] || echo "$said" | tail -n 1
        [ -z "$heard" ] || tell
        failed=1
    fi
}

# Neither path has a space in it: mktemp makes none, and a home folder has none on the systems this runs on.
data="--data $work/data"
look="--root $work --docker-socket $work/none.sock"
missing='OpenSSL (libssl), and we found none here that works'

run 0 'senn ' version
run 0 'web ' probes
run 0 'terminal' plugins $data
run 0 'terminal' plugin show terminal $data
run 2 'always there' plugin on terminal $data
run 2 'always there' plugin off terminal $data
run 0 "$missing" checkup $look $data
# The weekly note names only a few of the things we could not see, so the sentence may not be in it.
run 0 '# Weekly note' weekly $look $data
id=$(ls "$work/data/records" | head -n 1)
run 0 'Noted' answer "${id%.json}" intended $data
run 0 "${id%.json}" answers $data
run 0 'is off' judge show $data
run 0 '<<<DATA ' judge preview $data
# This one also shows that libssl was really not found.
run 0 "$missing" judge use http --url https://127.0.0.1:1/v1 --model made-up $data
run 1 "$missing" judge try $data
run 0 "$missing" judge show $data
# One that loads, and has nothing of what .NET needs: the library for mathematics under that name.
mkdir "$work/broken"
cp "$(ldd "$senn" | awk '$1 == "libm.so.6" { print $3 }')" "$work/broken/libssl.so.3"
none="$work/broken"
run 0 "$missing" judge show $data
none="$work/none"
run 0 "no second opinion this time, because an https address needs $missing" checkup $look $data
# An address on this machine needs no TLS. Nobody answers there, and that is all.
run 0 'is on' judge use http --url http://127.0.0.1:1/v1 --model made-up $data
run 1 'no answer came back' judge try $data
run 0 'is off' judge off $data

# A plugin that starts a scanner, both without and with libssl. The scanner, its list and the Docker that it needs are made up.
mkdir -m 700 "$work/scanner" "$work/scanner/db" "$work/scanned"
image=sha256:0000000000000000000000000000000000000000000000000000000000000001
echo 'made up' > "$work/scanner/db/trivy.db"
echo '{}' > "$work/scanner/db/metadata.json"
cat > "$work/scanner/trivy" <<END
#!/bin/sh
echo "asked: \$*" >> "$work/scanner.log"
say() { echo "answered: \$1" >> "$work/scanner.log"; echo "\$1"; }
case \$1 in
version) say '{"Version":"0.77.0","VulnerabilityDB":{"UpdatedAt":"$(date -u +%Y-%m-%dT%H:%M:%SZ)"}}' ;;
*) say '{"SchemaVersion":2,"Metadata":{"ImageID":"$image"},"Results":[{"Vulnerabilities":[{"VulnerabilityID":"CVE-2029-1","PkgName":"libexample","InstalledVersion":"1","FixedVersion":"2","Severity":"CRITICAL"}]}]}' ;;
esac
END
chmod 700 "$work/scanner/trivy"
cat > "$work/docker.py" <<END
import http.server, select, socketserver, sys, threading
answers = {
    '/containers/json': '[{"Id":"c1","Names":["/shop"],"State":"running"}]',
    '/containers/c1/json': '{"Id":"c1","Name":"/shop","Image":"$image","State":{"Status":"running"},"Config":{"Image":"shop:1","User":"1000"},"HostConfig":{"NetworkMode":"default"},"NetworkSettings":{"Ports":{}},"Mounts":[]}',
    '/system/df': '{"Images":[{"Id":"$image","Containers":1,"Size":1000,"SharedSize":0}],"BuildCache":[]}',
    '/volumes': '{"Volumes":[]}',
}
def log(line):
    with open('$work/Docker.log', 'a') as to:
        print(line, file=to)
class Docker(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        log('asked: ' + self.path)
        body = answers.get(self.path.split('?')[0])
        self.send_response(200 if body else 404)
        self.send_header('Content-Length', str(len(body or '')))
        self.send_header('Connection', 'close')  # we do close it, and who is not told may ask the next thing on it
        self.end_headers()
        self.wfile.write((body or '').encode())
        log(f'answered: {200 if body else 404} {body or ""}')
    def log_message(self, *_): pass
threading.Thread(target=socketserver.UnixStreamServer(sys.argv[1], Docker).serve_forever, daemon=True).start()
print('ready', flush=True)
select.select([sys.stdin], [], [], 120)  # until the script is gone, however it ended, and two minutes at most
END
mkfifo -m 600 "$work/alive" "$work/ready"
# Opened here and for both ways first: so nobody waits for the other side, also when we are stopped in between.
exec 3<> "$work/alive" 4<> "$work/ready" 5< "$work/alive" 6< "$work/ready"
python3 -I "$work/docker.py" "$work/docker.sock" <&5 >&4 3>&- 4>&- 5<&- 6<&- &
exec 4>&- 5<&-
read -r ready <&6 || { echo 'The made-up Docker did not start. What python3 said about it is above.'; exit 1; }
exec 6<&-
data="--data $work/scanned"
for none in "$work/none" ""; do
    [ -n "$none" ] && echo 'The scanner without libssl:' || echo 'The scanner with libssl:'
    run 0 'Found:     trivy 0.77.0.' plugin on known-holes --program "$work/scanner/trivy" --list "$work/scanner" $data
    run 0 'trivy 0.77.0.' plugin try known-holes $data
    : > "$work/Docker.log"
    : > "$work/scanner.log"
    heard=yes
    run 0 'has known holes with a fix: 1 critical' checkup --root "$work" --docker-socket "$work/docker.sock" $data
    heard=
    run 0 'known-holes is off.' plugin off known-holes $data
done
exit $failed
