//go:build unix

package virt

import (
	"cmp"
	"context"
	"fmt"
	"net/http"
	"net/url"
	"regexp"
	"slices"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/pkgs"
	"bastion-agent/unix/sys"
)

// Zeigt, für welche laufenden Container es ein neueres Image gibt. Verglichen wird nur die Prüfsumme des Tags an der Registry
// (HEAD, zählt bei Docker Hub nicht als Pull), geladen wird nichts. Der Agent meldet sich nur anonym an, hinterlegte
// Zugangsdaten liest er nicht.

const (
	hub       = "registry-1.docker.io"
	maxImages = 100
	keep      = 6 * time.Hour
	manifests = "application/vnd.oci.image.index.v1+json, application/vnd.docker.distribution.manifest.list.v2+json, application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json"
)

type reference struct{ registry, repository, tag string }

func (r reference) String() string {
	name := r.registry + "/" + r.repository
	if r.registry == hub {
		name = strings.TrimPrefix(r.repository, "library/")
	}
	return name + ":" + r.tag
}

var (
	repositoryName = regexp.MustCompile(`^[a-z0-9]+(?:[._-]+[a-z0-9]+)*(?:/[a-z0-9]+(?:[._-]+[a-z0-9]+)*)*$`)
	tagName        = regexp.MustCompile(`^[A-Za-z0-9_][A-Za-z0-9._-]{0,127}$`)
	registryName   = regexp.MustCompile(`^[A-Za-z0-9](?:[A-Za-z0-9.-]*[A-Za-z0-9])?(?::\d{1,5})?$`)
	challenge      = regexp.MustCompile(`(\w+)="([^"]*)"`)
)

// parseImage zerlegt einen Image-Namen wie Docker selbst. Nichts kommt bei fester Prüfsumme (name@sha256:…, soll sich nicht ändern).
func parseImage(image string) *reference {
	if strings.Contains(image, "@") || strings.HasPrefix(image, "sha256:") {
		return nil
	}
	r := reference{hub, image, "latest"}
	if first, rest, ok := strings.Cut(image, "/"); ok && (strings.ContainsAny(first, ".:") || first == "localhost") {
		r.registry, r.repository = first, rest
	}
	if i := strings.LastIndexByte(r.repository, ':'); i > strings.LastIndexByte(r.repository, '/') {
		r.repository, r.tag = r.repository[:i], r.repository[i+1:]
	}
	if r.registry == "docker.io" || r.registry == "index.docker.io" {
		r.registry = hub
	}
	if r.registry == hub && !strings.Contains(r.repository, "/") {
		r.repository = "library/" + r.repository
	}
	if !repositoryName.MatchString(r.repository) || !tagName.MatchString(r.tag) || !registryName.MatchString(r.registry) {
		return nil
	}
	return &r
}

// tokenAddress liest „Bearer realm="https://…",service="…",scope="…"“ aus der Antwort der Registry. Leer, wenn die Adresse nicht https ist.
func tokenAddress(header, repository string) string {
	scheme, rest, _ := strings.Cut(header, " ")
	if !strings.EqualFold(scheme, "Bearer") {
		return ""
	}
	values := map[string]string{}
	for _, m := range challenge.FindAllStringSubmatch(rest, -1) {
		values[m[1]] = m[2]
	}
	realm, err := url.Parse(values["realm"])
	if err != nil || realm.Scheme != "https" || realm.Host == "" {
		return ""
	}
	query := url.Values{"scope": {"repository:" + repository + ":pull"}}
	if s := values["service"]; s != "" {
		query.Set("service", s)
	}
	realm.RawQuery = query.Encode()
	return realm.String()
}

type outcome int

const (
	found outcome = iota
	private
	missing
	failed
)

type answer struct {
	outcome outcome
	digest  string
	until   time.Time
}

var answers = struct {
	sync.Mutex
	known map[reference]answer
}{known: map[reference]answer{}}

func digestOf(ctx context.Context, image reference) answer {
	answers.Lock()
	known, ok := answers.known[image]
	answers.Unlock()
	if ok && time.Now().Before(known.until) {
		return known
	}
	a := ask(ctx, image)
	// Fehler nur kurz merken, sonst bliebe eine kurze Störung den halben Tag stehen.
	a.until = time.Now().Add(keep)
	if a.outcome == failed {
		a.until = time.Now().Add(15 * time.Minute)
	}
	answers.Lock()
	defer answers.Unlock()
	answers.known[image] = a
	return a
}

var registries = &http.Client{Timeout: 20 * time.Second}

func ask(ctx context.Context, image reference) answer {
	request := func(method, address, token string) (*http.Response, error) {
		r, err := http.NewRequestWithContext(ctx, method, address, nil)
		if err != nil {
			return nil, err
		}
		r.Header.Set("User-Agent", "Bastion-Agent")
		if method == http.MethodHead {
			r.Header.Set("Accept", manifests)
		}
		if token != "" {
			r.Header.Set("Authorization", "Bearer "+token)
		}
		return registries.Do(r)
	}
	denied := func(r *http.Response) bool {
		return r.StatusCode == http.StatusUnauthorized || r.StatusCode == http.StatusForbidden
	}
	manifest := fmt.Sprintf("https://%s/v2/%s/manifests/%s", image.registry, image.repository, image.tag)
	response, err := request(http.MethodHead, manifest, "")
	if err != nil {
		return answer{outcome: failed}
	}
	response.Body.Close()
	if response.StatusCode == http.StatusUnauthorized {
		address := tokenAddress(response.Header.Get("WWW-Authenticate"), image.repository)
		if address == "" {
			return answer{outcome: private}
		}
		login, err := request(http.MethodGet, address, "")
		if err != nil {
			return answer{outcome: failed}
		}
		data := readAll(login)
		if denied(login) {
			return answer{outcome: private}
		}
		n, err := sys.Parse(data)
		if err != nil || login.StatusCode != http.StatusOK {
			return answer{outcome: failed}
		}
		if response, err = request(http.MethodHead, manifest, cmp.Or(n.Get("token").Str(), n.Get("access_token").Str())); err != nil {
			return answer{outcome: failed}
		}
		response.Body.Close()
	}
	digest := response.Header.Get("Docker-Content-Digest")
	switch {
	case denied(response):
		return answer{outcome: private}
	case response.StatusCode == http.StatusNotFound:
		return answer{outcome: missing}
	case response.StatusCode != http.StatusOK || digest == "":
		return answer{outcome: failed}
	}
	return answer{outcome: found, digest: digest}
}

type usedImage struct {
	container string
	image     reference
	digests   []string
}

func scanImages(ctx context.Context, notes *[]string) ([]pkgs.Extra, error) {
	if !HasDocker() {
		return nil, nil
	}
	used, err := usedImages(ctx)
	if err != nil {
		*notes = append(*notes, "Docker antwortet nicht: "+err.Error())
		return nil, nil
	}
	results := map[reference]answer{}
	var mu sync.Mutex
	var all sync.WaitGroup
	slots := make(chan struct{}, 4)
	for _, u := range used {
		mu.Lock()
		_, asked := results[u.image]
		if !asked && len(results) < maxImages {
			results[u.image] = answer{outcome: failed}
			all.Go(func() {
				slots <- struct{}{}
				defer func() { <-slots }()
				a := digestOf(ctx, u.image)
				mu.Lock()
				defer mu.Unlock()
				results[u.image] = a
			})
		}
		mu.Unlock()
	}
	all.Wait()
	return compareImages(used, results, notes), nil
}

func compareImages(used []usedImage, results map[reference]answer, notes *[]string) []pkgs.Extra {
	for _, n := range []struct {
		outcome outcome
		text    string
	}{{private, "Docker-Images aus einer Registry mit Anmeldung, nicht prüfbar"}, {missing, "Docker-Images, deren Tag es an der Registry nicht mehr gibt"}, {failed, "Docker-Images, deren Registry nicht geantwortet hat"}} {
		var names []string
		for image, a := range results {
			if a.outcome == n.outcome {
				names = append(names, image.String())
			}
		}
		if len(names) == 0 {
			continue
		}
		slices.Sort(names)
		text := n.text + ": " + strings.Join(names[:min(len(names), 8)], ", ")
		if len(names) > 8 {
			text += fmt.Sprintf(" und %d weitere", len(names)-8)
		}
		*notes = append(*notes, text)
	}
	var list []pkgs.Extra
	for _, u := range used {
		if a := results[u.image]; a.digest != "" && !slices.Contains(u.digests, a.digest) {
			list = append(list, pkgs.Extra{Id: "docker:" + u.container, Name: u.container, Source: "docker", Version: sys.Str(shortDigest(u.digests[0])), Available: sys.Str(shortDigest(a.digest)),
				Note: sys.Ptr("Für " + u.image.String() + " gibt es ein neueres Image.")})
		}
	}
	slices.SortStableFunc(list, func(a, b pkgs.Extra) int { return cmp.Compare(strings.ToLower(a.Name), strings.ToLower(b.Name)) })
	return list
}

func shortDigest(digest string) string {
	if strings.HasPrefix(digest, "sha256:") && len(digest) > 19 {
		return digest[7:19]
	}
	return digest
}

func usedImages(ctx context.Context) ([]usedImage, error) {
	// Nur laufende: Ein gestoppter Container holt sich ohnehin erst beim Start wieder etwas.
	rows, err := query(ctx, "containers/json")
	if err != nil {
		return nil, err
	}
	var used []usedImage
	for i, row := range rows.Items() {
		if i == 300 {
			break
		}
		// Der Name aus der Einrichtung zählt: In der Liste steht nur noch die Prüfsumme, sobald der Tag lokal weitergewandert ist.
		inspect, err := query(ctx, "containers/"+row.Get("Id").Str()+"/json")
		if err != nil {
			return nil, err
		}
		image := parseImage(inspect.Get("Config", "Image").Str())
		if image == nil || inspect.Get("Image").Str() == "" {
			continue
		}
		info, err := query(ctx, "images/"+url.PathEscape(inspect.Get("Image").Str())+"/json")
		if err != nil {
			continue
		}
		u := usedImage{container: container(row).Name, image: *image}
		for _, d := range info.Get("RepoDigests").Items() {
			u.digests = append(u.digests, d.Str()[strings.IndexByte(d.Str(), '@')+1:])
		}
		// Ohne Prüfsumme einer Registry ist das Image hier gebaut worden, da gibt es nichts zu vergleichen.
		if len(u.digests) > 0 {
			used = append(used, u)
		}
	}
	return used, nil
}
