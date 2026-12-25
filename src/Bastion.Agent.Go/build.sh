#!/bin/sh
# Baut die Pakete des Go-Agents für alle Systeme: build.sh VERSION ZIELORDNER [KENNUNG ...]
# Ohne cgo entsteht je System eine einzige Datei, die keine Bibliotheken braucht.
set -eu
version=$1
target=$2
shift 2
cd "$(dirname "$0")"

# Kennung GOOS GOARCH und die kleinste Ausstattung, mit der der Prozessor auskommen muss.
platforms='
go-linux-x64 linux amd64 GOAMD64=v1
go-linux-x86 linux 386 GO386=softfloat
go-linux-arm64 linux arm64 GOARM64=v8.0
go-linux-arm linux arm GOARM=5
go-linux-mips linux mips GOMIPS=softfloat
go-linux-mipsle linux mipsle GOMIPS=softfloat
go-linux-mips64 linux mips64 GOMIPS64=softfloat
go-linux-mips64le linux mips64le GOMIPS64=softfloat
go-linux-riscv64 linux riscv64 GORISCV64=rva20u64
go-freebsd-x64 freebsd amd64 GOAMD64=v1
go-freebsd-x86 freebsd 386 GO386=softfloat
go-freebsd-arm64 freebsd arm64 GOARM64=v8.0
go-freebsd-arm freebsd arm GOARM=7
'

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$target"
echo "$platforms" | while read -r rid os arch extra; do
    [ -n "$rid" ] || continue
    if [ $# -gt 0 ]; then case " $* " in *" $rid "*) ;; *) continue ;; esac; fi
    mkdir "$work/$rid"
    env CGO_ENABLED=0 GOOS="$os" GOARCH="$arch" "$extra" go build -trimpath -ldflags "-s -w -X main.version=$version -X main.rid=$rid" -o "$work/$rid/bastion-agent" .
    tar -czf "$target/bastion-agent-$rid.tar.gz" -C "$work/$rid" --owner=0 --group=0 bastion-agent
    echo "$rid $(wc -c < "$work/$rid/bastion-agent") $(wc -c < "$target/bastion-agent-$rid.tar.gz")"
done
