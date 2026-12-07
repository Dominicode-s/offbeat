# Offbeat

A training companion for osu! players. Find the right offset for your hardware, drill streams and rhythm with accurate timing, and track your progress.

Offbeat is an independent project. It is not affiliated with or endorsed by osu! or ppy Pty Ltd, and it never reads, writes or interacts with the osu! game process.

> Status: early development. Nothing to download yet.

## Building

Requires Go (see `go.mod` for the version). No C compiler is needed.

```sh
go build -o offbeat.exe ./cmd/offbeat
go test ./...
```

The Windows build can be cross-compiled from any OS:

```sh
GOOS=windows GOARCH=amd64 CGO_ENABLED=0 go build -o offbeat.exe ./cmd/offbeat
```

## License

[MIT](LICENSE).

## Contributing

Work is tracked in [issues](https://github.com/Dominicode-s/offbeat/issues), grouped by milestone. Branches are named `<type>/<issue>-<slug>`, for example `feat/3-raw-input`, where type is one of `feat`, `fix`, `chore` or `docs`.
