<?php

/*
 * Läuft auf der OPNsense mit deren eigenem PHP, gestartet vom Bastion-Agent (manage.go). Es ruft dieselben Klassen auf wie ihre
 * Weboberfläche: Prüfung der Eingaben, Verlauf der Einstellungen und Dienste bleiben also Sache der OPNsense.
 *
 * Der Auftrag kommt als JSON über die Standardeingabe, jede Antwort ist eine Zeile mit dem Vorsatz „@bastion “.
 */

require_once '/usr/local/opnsense/mvc/script/load_phalcon.php';

use OPNsense\Core\Config;

const SECRET = '/(privkey|psk|passw|secret|^key$|private.?key)/i';

function answer(array $line): void
{
    echo "\n@bastion ", json_encode($line, JSON_INVALID_UTF8_SUBSTITUTE | JSON_UNESCAPED_SLASHES | JSON_UNESCAPED_UNICODE), "\n";
    flush();
}

function plain(string $text): string
{
    return trim(html_entity_decode(strip_tags(preg_replace('/<br\s*\/?>/i', "\n", $text)), ENT_QUOTES | ENT_HTML5));
}

/* ---- Lesen ---- */

function hidden($object, string $name)
{
    return (function () use ($name) {
        return $this->$name ?? null;
    })->call($object);
}

function at($model, string $path)
{
    foreach (array_filter(explode('.', $path), 'strlen') as $step) {
        $model = $model?->$step;
    }
    return $model;
}

/* Felder in Unterordnern heißen „option_data.routers“. Geheimnisse gehen nie hinaus, nur ob sie gesetzt sind. */
function fields($node, string $prefix = ''): iterable
{
    foreach ($node->iterateItems() as $name => $field) {
        if (method_exists($field, 'isArrayType') && $field->isArrayType()) {
            continue;
        }
        if ($field->isContainer()) {
            yield from fields($field, $prefix . $name . '.');
        } else {
            yield $prefix . $name => $field;
        }
    }
}

/* Einfache Listen nennen ihren Text erst ab 25.x selbst, davor steht er nur in der Auswahl. */
function described($field, string $value): string
{
    if (method_exists($field, 'getDescription')) {
        return (string)$field->getDescription();
    }
    $options = $field->getNodeData();
    if (!is_array($options) || $value === '') {
        return $value;
    }
    $names = [];
    foreach ($options as $key => $option) {
        if (is_array($option) && !empty($option['selected']) && (string)$key !== '') {
            $names[] = $option['value'] ?? $key;
        }
    }
    return $names ? implode(', ', $names) : $value;
}

function values($node): array
{
    $row = [];
    foreach (fields($node) as $name => $field) {
        $value = (string)$field;
        if (preg_match(SECRET, $name)) {
            $row[$name] = $value === '' ? '' : '***';
            continue;
        }
        $row[$name] = $value;
        $text = plain(described($field, $value));
        if ($text !== $value) {
            $row['%' . $name] = $text;
        }
    }
    return $row;
}

function shape($node): array
{
    $list = [];
    foreach (fields($node) as $name => $field) {
        $about = ['type' => preg_replace('/Field$/', '', (new ReflectionClass($field))->getShortName()), 'default' => (string)$field];
        if ($field->isRequired()) {
            $about['required'] = true;
        }
        $options = preg_match(SECRET, $name) ? null : $field->getNodeData();
        if (is_array($options)) {
            $many = !empty(hidden($field, 'internalMultiSelect'));
            $about['options'] = [];
            foreach (array_slice($options, 0, 700, true) as $key => $option) {
                if ($many && (string)$key === '') {
                    continue;
                }
                $about['options'][] = [(string)$key, plain((string)(is_array($option) ? ($option['value'] ?? $key) : $option))];
            }
            if ($many) {
                $about['many'] = true;
            }
        }
        $list[$name] = $about;
    }
    return $list;
}

function readArea(array $area): array
{
    foreach ((array)$area['model'] as $class) {
        if (!class_exists($class)) {
            continue;
        }
        $model = new $class();
        $node = at($model, $area['path'] ?? '');
        if ($node === null) {
            continue;
        }
        if ($node === $model || !$node->isArrayType()) {
            return ['rows' => [values($node)], 'fields' => shape($node), 'single' => true];
        }
        $rows = [];
        foreach ($node->iterateItems() as $id => $item) {
            $rows[] = ['.id' => (string)$id] + values($item);
        }
        /* Eine leere Zeile nur im Arbeitsspeicher: Sie zeigt Vorgaben und Auswahl, gespeichert wird sie nicht. */
        return ['rows' => $rows, 'fields' => shape($node->add())];
    }
    return ['missing' => true];
}

/* ---- Regeln aus der alten Oberfläche, die noch nicht zum neuen Modell gehören ---- */

function legacyNodes(string $list): array
{
    $config = Config::getInstance()->object();
    $nodes = [];
    $from = ['filter' => $config->filter->rule ?? [], 'nat' => $config->nat->rule ?? [], 'outbound' => $config->nat->outbound->rule ?? []][$list] ?? [];
    foreach ($from as $node) {
        $nodes[] = $node;
    }
    return $nodes;
}

function legacyId($node): string
{
    return substr(sha1($node->asXML()), 0, 20);
}

function legacySide($side): string
{
    if ($side === null || count($side->children()) === 0) {
        return '';
    }
    $text = isset($side->any) ? 'any' : (string)($side->network ?? '');
    $text = $text !== '' ? $text : (string)($side->address ?? '');
    return (isset($side->not) ? '! ' : '') . $text;
}

function legacyRows(string $list): array
{
    if ($list === 'nat' && class_exists('\OPNsense\Firewall\DNat')) {
        return [];
    }
    $rows = [];
    foreach (legacyNodes($list) as $node) {
        $row = ['.id' => legacyId($node), 'list' => $list, 'disabled' => isset($node->disabled) && (string)$node->disabled !== '0' ? '1' : '0'];
        foreach (['type', 'interface', 'direction', 'ipprotocol', 'protocol', 'target', 'local-port', 'sourceport', 'dstport', 'natport', 'descr', 'category', 'gateway', 'floating'] as $name) {
            $row[$name] = (string)($node->$name ?? '');
        }
        foreach (['source', 'destination'] as $side) {
            $row[$side] = legacySide($node->$side ?? null);
            $row[$side . '.port'] = (string)($node->$side->port ?? '');
        }
        $row['log'] = isset($node->log) ? '1' : '0';
        $rows[] = $row;
    }
    return $rows;
}

function legacyChange(array $step): array
{
    $config = Config::getInstance();
    $config->lock();
    $found = null;
    foreach (legacyNodes($step['list']) as $node) {
        if (legacyId($node) === $step['id']) {
            $found = $node;
            break;
        }
    }
    if ($found === null) {
        return ['ok' => false, 'gone' => true];
    }
    $together = [$found];
    $partner = (string)($found->{'associated-rule-id'} ?? '');
    if ($step['list'] === 'nat' && $partner !== '' && $partner !== 'pass') {
        foreach (legacyNodes('filter') as $node) {
            if ((string)($node->{'associated-rule-id'} ?? '') === $partner) {
                $together[] = $node;
            }
        }
    }
    foreach ($together as $node) {
        if ($step['verb'] === 'remove') {
            $dom = dom_import_simplexml($node);
            $dom->parentNode->removeChild($dom);
        } elseif ($step['verb'] === 'disable') {
            $node->disabled = '1';
        } else {
            unset($node->disabled);
        }
    }
    $config->save();
    return ['ok' => true];
}

/* ---- Aufrufe ---- */

function controller(string $class, string $method = 'POST', array $post = [], array $get = [])
{
    if (!preg_match('/^OPNsense\\\\[A-Za-z0-9]+\\\\Api\\\\[A-Za-z0-9]+Controller$/', $class) || !class_exists($class)) {
        return null;
    }
    $_SERVER['REQUEST_METHOD'] = $method;
    $_GET = $get;
    $_POST = $post;
    $_REQUEST = $get + $post;
    $c = new $class();
    $c->request = new \OPNsense\Mvc\Request();
    $c->response = new \OPNsense\Mvc\Response();
    /* Ohne Konstruktor: Eine Sitzung der Weboberfläche soll hier nicht entstehen. */
    $c->session = (new ReflectionClass('\OPNsense\Mvc\Session'))->newInstanceWithoutConstructor();
    (function () {
        $this->payload = [];
    })->call($c->session);
    (function () {
        $this->logged_in_user = 'root';
    })->call($c);
    $c->initialize();
    return $c;
}

function perform(string $class, string $action, array $args, string $method, array $post, array $get = []): array
{
    $c = controller($class, $method, $post, $get);
    if ($c === null || !preg_match('/^[A-Za-z]+$/', $action) || !(method_exists($c, $action . 'Action') || method_exists($c, '__call'))) {
        return ['ok' => false, 'missing' => true];
    }
    $data = $c->{$action . 'Action'}(...array_map('strval', array_values($args)));
    $line = ['ok' => true, 'data' => $data];
    if (is_array($data)) {
        $how = strtolower(trim((string)(is_scalar($data['result'] ?? null) ? $data['result'] : (is_scalar($data['status'] ?? null) ? $data['status'] : ''))));
        if (in_array($how, ['failed', 'error', 'not found'], true) || str_starts_with($how, 'error')) {
            $line['ok'] = false;
            $line['error'] = plain((string)($data['status_msg'] ?? $data['message'] ?? $data['title'] ?? ''));
        }
        if (!empty($data['validations'])) {
            $line['ok'] = false;
            $line['validations'] = [];
            foreach ($data['validations'] as $field => $text) {
                $name = strpos((string)$field, '.') === false ? (string)$field : substr($field, strpos($field, '.') + 1);
                $line['validations'][$name] = plain(implode(' ', (array)$text));
            }
        }
        if (isset($data['uuid'])) {
            $line['id'] = (string)$data['uuid'];
        }
    }
    return $line;
}

function nested(array $flat): array
{
    $tree = [];
    foreach ($flat as $name => $value) {
        $at = &$tree;
        foreach (explode('.', $name) as $step) {
            if (!isset($at[$step]) || !is_array($at[$step])) {
                $at[$step] = [];
            }
            $at = &$at[$step];
        }
        $at = (string)$value;
        unset($at);
    }
    return $tree;
}

/*
 * Legt einen Eintrag an oder ändert ihn. „seen“ sind die Werte, die beim Bearbeiten zu sehen waren: Hat sie inzwischen jemand anders
 * geändert, bleibt alles, wie es ist. „keep“ sind Felder, die die OPNsense bei jedem Speichern wieder braucht.
 */
function save(array $step): array
{
    $class = null;
    foreach ((array)$step['model'] as $name) {
        if (class_exists($name) && at(new $name(), $step['path']) !== null) {
            $class = $name;
            break;
        }
    }
    if ($class === null) {
        return ['ok' => false, 'missing' => true];
    }
    $list = at(new $class(), $step['path']);
    $values = $step['values'] ?? [];
    $id = $step['id'] ?? null;
    $row = null;
    if ($id === null && !empty($step['match'])) {
        foreach ($list->iterateItems() as $key => $item) {
            $now = values($item);
            $same = true;
            foreach ($step['match'] as $field) {
                $same = $same && isset($values[$field]) && strcasecmp($now[$field] ?? '', (string)$values[$field]) === 0;
            }
            if ($same) {
                [$id, $row] = [(string)$key, $now];
                break;
            }
        }
    } elseif ($id !== null) {
        foreach ($list->iterateItems() as $key => $item) {
            if ((string)$key === (string)$id) {
                $row = values($item);
            }
        }
        if ($row === null) {
            return ['ok' => false, 'gone' => true];
        }
        foreach ($step['seen'] ?? [] as $field => $value) {
            if (array_key_exists($field, $row) && $row[$field] !== (string)$value && $row[$field] !== (string)($values[$field] ?? null)) {
                return ['ok' => false, 'changed' => $field, 'now' => $row[$field]];
            }
        }
    }
    $known = [];
    foreach (fields($list->add()) as $name => $field) {
        $known[$name] = true;
    }
    foreach ($step['extra'] ?? [] as $name) {
        $known[$name] = true;
    }
    if ($row !== null) {
        foreach ($step['keep'] ?? [] as $name) {
            if (!array_key_exists($name, $values) && isset($row[$name])) {
                $values[$name] = $row[$name];
            }
        }
        if (isset($step['network']) && !isset($values['network'])) {
            $values['network'] = ($row['subnet'] ?? '') . '/' . ($row['subnet_bits'] ?? '');
        }
    }
    /* Ein- und Ausschalter heißen je nach Version andersherum. */
    foreach (['enabled' => 'disabled', 'disabled' => 'enabled'] as $one => $other) {
        if (isset($values[$one]) && !isset($known[$one]) && isset($known[$other])) {
            $values[$other] = $values[$one] === '1' ? '0' : '1';
            unset($values[$one]);
        }
    }
    $ignored = array_values(array_diff(array_keys($values), array_keys($known)));
    $post = [$step['form'] => nested(array_intersect_key($values, $known))];
    $line = perform($step['controller'], $row !== null ? $step['set'] : $step['add'], $row !== null ? [$id] : [], 'POST', $post);
    $line['id'] = $line['id'] ?? $id;
    $line['created'] = $row === null;
    if ($ignored) {
        $line['ignored'] = $ignored;
    }
    return $line;
}

function setAll(array $step): array
{
    return perform($step['controller'], $step['set'] ?? 'set', [], 'POST', [$step['form'] => nested($step['values'])]);
}

function run(array $step): array
{
    switch ($step['do'] ?? '') {
        case 'save':
            return save($step);
        case 'settings':
            return setAll($step);
        case 'legacy':
            return legacyChange($step);
        case 'call':
            return perform($step['controller'], $step['action'], $step['args'] ?? [], $step['method'] ?? 'POST', $step['post'] ?? [], $step['get'] ?? []);
        case 'restore':
            $config = Config::getInstance();
            $config->backup();
            if (!$config->restoreBackup($step['file'])) {
                return ['ok' => false, 'error' => 'Die OPNsense nimmt die Sicherung nicht an.'];
            }
            $config->save();
            return ['ok' => true];
        case 'read':
            foreach ($step['areas'] ?? [] as $area) {
                try {
                    $line = readArea($area);
                } catch (\Throwable $e) {
                    $line = ['error' => plain($e->getMessage())];
                }
                answer(['key' => $area['key']] + $line);
            }
            foreach ($step['legacy'] ?? [] as $key => $list) {
                answer(['key' => $key, 'rows' => legacyRows($list)]);
            }
            foreach ($step['calls'] ?? [] as $call) {
                try {
                    $line = perform($call['controller'], $call['action'], $call['args'] ?? [], $call['method'] ?? 'GET', $call['post'] ?? [], $call['get'] ?? []);
                } catch (\Throwable $e) {
                    $line = ['ok' => false, 'error' => plain($e->getMessage())];
                }
                answer(['key' => $call['key']] + $line);
            }
            return ['ok' => true, 'end' => true];
    }
    return ['ok' => false, 'missing' => true];
}

$step = json_decode(stream_get_contents(STDIN), true) ?? [];
$_SERVER['REMOTE_ADDR'] = '';
$_SERVER['SCRIPT_NAME'] = $_SERVER['REQUEST_URI'] = 'Bastion' . (empty($step['label']) ? '' : ' (' . $step['label'] . ')');
$_SERVER['REQUEST_METHOD'] = 'GET';
Config::getInstance()->setRevisionContext(['username' => ($step['by'] ?? 'root') . '@Bastion']);
try {
    answer(run($step));
} catch (\OPNsense\Base\UserException $e) {
    $title = method_exists($e, 'getTitle') ? plain((string)$e->getTitle()) : '';
    answer(['ok' => false, 'error' => trim(($title === '' ? '' : $title . ': ') . plain($e->getMessage()))]);
} catch (\Throwable $e) {
    answer(['ok' => false, 'error' => plain($e->getMessage()), 'crash' => get_class($e) . ' ' . basename($e->getFile()) . ':' . $e->getLine()]);
}
