//go:build unix

// Package virt steuert Docker über die Engine-API am Unix-Socket und Proxmox VE über pvesh.
package virt

import (
	"bytes"
	"cmp"
	"context"
	"encoding/binary"
	"fmt"
	"io"
	"math"
	"net"
	"net/http"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/sys"
)

const (
	noDocker  = "Docker läuft auf diesem Gerät nicht."
	maxOutput = 200_000
)

var containerId = regexp.MustCompile(`^[0-9a-f]{12,64}$`)

func socket() string {
	if !sys.Linux {
		return ""
	}
	return sys.First("/var/run/docker.sock", "/run/docker.sock")
}

// HasDocker: Der Socket ist da. Auf dem Mac läuft Docker in der Anmeldung eines Benutzers, dort bleibt es unbekannt.
func HasDocker() bool { return socket() != "" }

var docker = &http.Client{Transport: &http.Transport{DisableKeepAlives: true, DialContext: func(ctx context.Context, _, _ string) (net.Conn, error) {
	return (&net.Dialer{}).DialContext(ctx, "unix", socket())
}}}

// call fragt die Engine. Die Antwort kommt mit Status, auch wenn er einen Fehler nennt.
func call(ctx context.Context, method, path string) (int, []byte, error) {
	request, err := http.NewRequestWithContext(ctx, method, "http://docker/v1.41/"+path, nil)
	if err != nil {
		return 0, nil, err
	}
	answer, err := docker.Do(request)
	if err != nil {
		return 0, nil, err
	}
	defer answer.Body.Close()
	data, err := io.ReadAll(io.LimitReader(answer.Body, 32<<20))
	return answer.StatusCode, data, err
}

func query(ctx context.Context, path string) (sys.Node, error) {
	status, data, err := call(ctx, http.MethodGet, path)
	if err != nil {
		return sys.Node{}, err
	}
	if status != http.StatusOK {
		return sys.Node{}, fmt.Errorf("%d", status)
	}
	return sys.Parse(string(data))
}

// Raw, Describe und Moment braucht auch der Bereich „Container“ im Reiter „System“.
func Raw(ctx context.Context, path string) (sys.Node, error) { return query(ctx, path) }
func Describe(row sys.Node) Container                        { return container(row) }
func Moment(n sys.Node) *time.Time                           { return moment(n) }

func silent(err error) sys.Result { return sys.Fail("Docker antwortet nicht: " + err.Error()) }

// Container ist ContainerDto.
type Container struct {
	Id          string     `json:"id"`
	Name        string     `json:"name"`
	Image       string     `json:"image"`
	State       string     `json:"state"`
	Status      string     `json:"status"`
	Ports       []string   `json:"ports"`
	Created     *time.Time `json:"created"`
	CpuPercent  *float64   `json:"cpuPercent"`
	MemoryBytes *int64     `json:"memoryBytes"`
	MemoryLimit *int64     `json:"memoryLimit"`
	Project     *string    `json:"project"`
	Health      *string    `json:"health"`
}

func Containers(ctx context.Context) ([]Container, error) {
	answer, err := query(ctx, "containers/json?all=1")
	if err != nil {
		return nil, err
	}
	rows := answer.Items()
	list := make([]Container, len(rows))
	// Für die Auslastung braucht Docker je Container etwa eine Sekunde.
	var all sync.WaitGroup
	slots := make(chan struct{}, 8)
	for i, row := range rows {
		c := &list[i]
		*c = container(row)
		if c.State != "running" {
			continue
		}
		all.Go(func() {
			slots <- struct{}{}
			defer func() { <-slots }()
			c.CpuPercent, c.MemoryBytes, c.MemoryLimit = stats(ctx, row.Get("Id").Str())
		})
	}
	all.Wait()
	slices.SortStableFunc(list, func(a, b Container) int {
		project := func(c Container) string { return cmp.Or(sys.Val(c.Project), "~") }
		return cmp.Or(cmp.Compare(project(a), project(b)), cmp.Compare(strings.ToLower(a.Name), strings.ToLower(b.Name)))
	})
	return list, nil
}

func short(id string) string { return id[:min(12, len(id))] }

func container(row sys.Node) Container {
	id := row.Get("Id").Str()
	c := Container{Id: short(id), Name: short(id), Image: row.Get("Image").Str(), State: cmp.Or(row.Get("State").Str(), "unknown"), Status: row.Get("Status").Str(),
		Ports: ports(row.Get("Ports").Items()), Project: sys.Str(row.Get("Labels", "com.docker.compose.project").Str())}
	if names := row.Get("Names").Items(); len(names) > 0 {
		c.Name = strings.TrimLeft(names[0].Str(), "/")
	}
	if at := row.Get("Created").Int(); at != nil && *at > 0 {
		c.Created = sys.Ptr(time.Unix(*at, 0).UTC())
	}
	c.Health = healthOf(c.Status)
	return c
}

func healthOf(status string) *string {
	for _, h := range [][2]string{{"(healthy)", "healthy"}, {"(unhealthy)", "unhealthy"}, {"health: starting", "starting"}} {
		if strings.Contains(status, h[0]) {
			return &h[1]
		}
	}
	return nil
}

func host(ip string) string {
	switch {
	case ip == "", ip == "0.0.0.0", ip == "::":
		return ""
	case strings.Contains(ip, ":"):
		return "[" + ip + "]:"
	}
	return ip + ":"
}

func ports(list []sys.Node) []string {
	found := []string{}
	for _, p := range list {
		if p.Get("PublicPort").Int() == nil {
			continue
		}
		text := fmt.Sprintf("%s%s→%s/%s", host(p.Get("IP").Str()), p.Get("PublicPort").Text(), p.Get("PrivatePort").Text(), p.Get("Type").Str())
		if !slices.Contains(found, text) && len(found) < 12 {
			found = append(found, text)
		}
	}
	return found
}

func stats(ctx context.Context, id string) (cpu *float64, memory, limit *int64) {
	answer, err := query(ctx, "containers/"+id+"/stats?stream=false")
	if err != nil {
		return nil, nil, nil
	}
	return usage(answer)
}

func usage(r sys.Node) (cpu *float64, memory, limit *int64) {
	now, before := r.Get("cpu_stats"), r.Get("precpu_stats")
	real := func(n sys.Node) float64 { return sys.Val(n.Real()) }
	if now.IsObject() && before.IsObject() {
		used := real(now.Get("cpu_usage", "total_usage")) - real(before.Get("cpu_usage", "total_usage"))
		system := real(now.Get("system_cpu_usage")) - real(before.Get("system_cpu_usage"))
		cpus := 1.0
		if n := now.Get("online_cpus").Real(); n != nil {
			cpus = *n
		}
		if system > 0 && used >= 0 {
			cpu = sys.Ptr(math.Round(used/system*cpus*1000) / 10)
		}
	}
	if memory = r.Get("memory_stats", "usage").Int(); memory != nil {
		// Wie „docker stats“: Der Seitencache zählt nicht mit.
		*memory -= sys.Val(r.Get("memory_stats", "stats", "inactive_file").Int())
		limit = r.Get("memory_stats", "limit").Int()
	}
	return cpu, memory, limit
}

func listContainers(ctx context.Context, _ sys.Request) sys.Result {
	if !HasDocker() {
		return sys.Fail(noDocker)
	}
	list, err := Containers(ctx)
	if err != nil {
		return silent(err)
	}
	result := sys.Data(fmt.Sprintf("%d Container", len(list)), list)
	if len(*result.Output) > maxOutput {
		return sys.Fail(fmt.Sprintf("Zu viele Container (%d) für eine Antwort.", len(list)))
	}
	return result
}

var containerOps = map[string]string{"start": "Container gestartet.", "stop": "Container gestoppt.", "restart": "Container neu gestartet.", "pause": "Container angehalten.", "unpause": "Container fortgesetzt."}

// checkContainer prüft die Angaben und nennt sonst den Fehler.
func checkContainer(args sys.Args) (path, problem string) {
	if !containerId.MatchString(args["id"]) {
		return "", "Ungültiger Container."
	}
	op := args["op"]
	if containerOps[op] == "" {
		return "", "Unbekannte Aktion."
	}
	path = "containers/" + args["id"] + "/" + op
	if op == "stop" || op == "restart" {
		path += "?t=20"
	}
	return path, ""
}

func containerAction(ctx context.Context, r sys.Request) sys.Result {
	path, problem := checkContainer(r.Args)
	if problem != "" {
		return sys.Fail(problem)
	}
	if !HasDocker() {
		return sys.Fail(noDocker)
	}
	status, data, err := call(ctx, http.MethodPost, path)
	if err != nil {
		return silent(err)
	}
	if status == http.StatusNoContent || status == http.StatusNotModified {
		return sys.Ok(containerOps[r.Args["op"]])
	}
	message := string(data)
	if n, err := sys.Parse(message); err == nil && n.Get("message").Str() != "" {
		message = n.Get("message").Str()
	}
	return sys.Fail(fmt.Sprintf("Docker meldet %d: %s", status, sys.Clean(message)))
}

func containerLogs(ctx context.Context, r sys.Request) sys.Result {
	id := r.Args["id"]
	if !containerId.MatchString(id) {
		return sys.Fail("Ungültiger Container.")
	}
	tail := 300
	if n, err := strconv.Atoi(r.Args["tail"]); err == nil {
		tail = min(max(n, 10), 2000)
	}
	if !HasDocker() {
		return sys.Fail(noDocker)
	}
	status, data, err := call(ctx, http.MethodGet, fmt.Sprintf("containers/%s/logs?stdout=1&stderr=1&timestamps=1&tail=%d", id, tail))
	if err == nil && status != http.StatusOK {
		err = fmt.Errorf("%d", status)
	}
	if err != nil {
		return silent(err)
	}
	text := sys.Clean(demux(data))
	// Als JSON verpackt wird es noch etwas länger, die Grenze gilt für die ganze Antwort.
	for limit := maxOutput; ; limit = limit * 9 / 10 {
		if len(text) > limit {
			text = strings.ToValidUTF8(text[len(text)-limit:], "")
		}
		if result := sys.Data(fmt.Sprintf("%d Zeilen", tail), text); len(*result.Output) <= maxOutput {
			return result
		}
	}
}

// demux: Ohne Terminal kommen die Zeilen in Rahmen mit 8 Byte Kopf (Strom, dreimal 0, Länge mit dem höchsten Byte zuerst).
func demux(data []byte) string {
	if len(data) < 8 || data[0] > 2 || !bytes.Equal(data[1:4], []byte{0, 0, 0}) {
		return string(data)
	}
	var b strings.Builder
	for len(data) >= 8 {
		size := int(binary.BigEndian.Uint32(data[4:8]))
		if data = data[8:]; size > len(data) {
			break
		}
		b.Write(data[:size])
		data = data[size:]
	}
	return b.String()
}

// ---------- Einzelheiten ----------

type (
	// ContainerDetail ist ContainerDetailDto.
	ContainerDetail struct {
		Id          string     `json:"id"`
		Name        string     `json:"name"`
		Image       string     `json:"image"`
		ImageId     *string    `json:"imageId"`
		State       string     `json:"state"`
		Health      *string    `json:"health"`
		Created     *time.Time `json:"created"`
		Started     *time.Time `json:"started"`
		Finished    *time.Time `json:"finished"`
		ExitCode    int64      `json:"exitCode"`
		OutOfMemory bool       `json:"outOfMemory"`
		Restart     string     `json:"restart"`
		RestartMax  int64      `json:"restartMax"`
		Restarts    int64      `json:"restarts"`
		HostName    *string    `json:"hostName"`
		Project     *string    `json:"project"`
		Service     *string    `json:"service"`
		Privileged  bool       `json:"privileged"`
		NetworkMode *string    `json:"networkMode"`
		CpuLimit    *float64   `json:"cpuLimit"`
		CpuPercent  *float64   `json:"cpuPercent"`
		MemoryBytes *int64     `json:"memoryBytes"`
		MemoryLimit *int64     `json:"memoryLimit"`
		Ports       []string   `json:"ports"`
		Networks    []network  `json:"networks"`
		Mounts      []mount    `json:"mounts"`
		Env         []string   `json:"env"`
	}
	network struct {
		Name    string  `json:"name"`
		Ip      *string `json:"ip"`
		Ip6     *string `json:"ip6"`
		Gateway *string `json:"gateway"`
		Mac     *string `json:"mac"`
	}
	mount struct {
		Type     string `json:"type"`
		Source   string `json:"source"`
		Target   string `json:"target"`
		Writable bool   `json:"writable"`
	}
)

func containerDetail(ctx context.Context, r sys.Request) sys.Result {
	id := r.Args["id"]
	if !containerId.MatchString(id) {
		return sys.Fail("Ungültiger Container.")
	}
	if !HasDocker() {
		return sys.Fail(noDocker)
	}
	status, data, err := call(ctx, http.MethodGet, "containers/"+id+"/json")
	if status == http.StatusNotFound {
		return sys.Fail("Diesen Container gibt es nicht mehr.")
	}
	if err == nil && status != http.StatusOK {
		err = fmt.Errorf("%d", status)
	}
	var d *ContainerDetail
	if err == nil {
		d, err = parseContainer(string(data))
	}
	if err != nil {
		return silent(err)
	}
	if d.State == "running" {
		var limit *int64
		d.CpuPercent, d.MemoryBytes, limit = stats(ctx, id)
		// Ohne eigene Grenze nennt Docker den Speicher des Geräts.
		if d.MemoryLimit == nil {
			d.MemoryLimit = limit
		}
	}
	return sys.Data(d.Name, d)
}

// parseContainer nimmt von den Umgebungsvariablen nur die Namen und vom Startbefehl nichts: Beides enthält oft Kennwörter.
func parseContainer(text string) (*ContainerDetail, error) {
	r, err := sys.Parse(text)
	if err != nil {
		return nil, err
	}
	state, config, hostConfig, net := r.Get("State"), r.Get("Config"), r.Get("HostConfig"), r.Get("NetworkSettings")
	str := func(n sys.Node, keys ...string) *string { return sys.Str(n.Get(keys...).Str()) }
	num := func(n sys.Node, keys ...string) int64 { return sys.Val(n.Get(keys...).Int()) }
	d := &ContainerDetail{Id: short(r.Get("Id").Str()), Name: strings.TrimLeft(r.Get("Name").Str(), "/"), Image: config.Get("Image").Str(),
		ImageId: sys.Str(short(strings.TrimPrefix(r.Get("Image").Str(), "sha256:"))), State: cmp.Or(state.Get("Status").Str(), "unknown"), Health: str(state, "Health", "Status"),
		Created: moment(r.Get("Created")), Started: moment(state.Get("StartedAt")), Finished: moment(state.Get("FinishedAt")), ExitCode: num(state, "ExitCode"), OutOfMemory: state.Get("OOMKilled").Bool(),
		Restart: cmp.Or(hostConfig.Get("RestartPolicy", "Name").Str(), "no"), RestartMax: num(hostConfig, "RestartPolicy", "MaximumRetryCount"), Restarts: num(r, "RestartCount"),
		HostName: str(config, "Hostname"), Project: str(config, "Labels", "com.docker.compose.project"), Service: str(config, "Labels", "com.docker.compose.service"),
		Privileged: hostConfig.Get("Privileged").Bool(), NetworkMode: str(hostConfig, "NetworkMode"), Ports: []string{}, Networks: []network{}, Mounts: []mount{}, Env: []string{}}
	if sys.Val(d.Health) == "none" {
		d.Health = nil
	}
	if nano, quota := num(hostConfig, "NanoCpus"), num(hostConfig, "CpuQuota"); nano > 0 {
		d.CpuLimit = sys.Ptr(float64(nano) / 1e9)
	} else if quota > 0 {
		d.CpuLimit = sys.Ptr(float64(quota) / float64(cmp.Or(max(num(hostConfig, "CpuPeriod"), 0), 100_000)))
	}
	if limit := num(hostConfig, "Memory"); limit > 0 {
		d.MemoryLimit = &limit
	}
	for _, name := range net.Get("Ports").Keys() {
		open := net.Get("Ports", name)
		if !open.IsList() {
			d.Ports = append(d.Ports, name+" (nur intern)")
		}
		for _, b := range open.Items() {
			if text := host(b.Get("HostIp").Str()) + b.Get("HostPort").Str() + "→" + name; !slices.Contains(d.Ports, text) {
				d.Ports = append(d.Ports, text)
			}
		}
	}
	for _, name := range net.Get("Networks").Keys() {
		n := net.Get("Networks", name)
		d.Networks = append(d.Networks, network{name, str(n, "IPAddress"), str(n, "GlobalIPv6Address"), str(n, "Gateway"), str(n, "MacAddress")})
	}
	for _, m := range r.Get("Mounts").Items() {
		source := m.Get("Source").Str()
		if m.Get("Type").Str() == "volume" {
			source = cmp.Or(m.Get("Name").Str(), source)
		}
		d.Mounts = append(d.Mounts, mount{m.Get("Type").Str(), source, m.Get("Destination").Str(), m.Get("RW").Text() != "0"})
	}
	slices.SortStableFunc(d.Mounts, func(a, b mount) int { return cmp.Compare(a.Target, b.Target) })
	for _, e := range config.Get("Env").Items() {
		if name, _, _ := strings.Cut(e.Str(), "="); name != "" {
			d.Env = append(d.Env, name)
		}
	}
	slices.Sort(d.Env)
	d.Ports, d.Networks, d.Mounts, d.Env = d.Ports[:min(len(d.Ports), 100)], d.Networks[:min(len(d.Networks), 50)], d.Mounts[:min(len(d.Mounts), 100)], d.Env[:min(len(d.Env), 200)]
	return d, nil
}

// „0001-01-01T00:00:00Z“ heißt bei Docker „noch nie“.
func moment(n sys.Node) *time.Time {
	t, err := time.Parse(time.RFC3339Nano, n.Str())
	if err != nil || t.Year() <= 1 {
		return nil
	}
	return &t
}
