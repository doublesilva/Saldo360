#!/usr/bin/env python3
"""Gera scripts/ci/test-shards.json a partir dos .trx de execucoes completas (balanceamento por duracao medida).

Uso (na raiz do repositorio): python3 scripts/ci/make-test-shards.py 10 EXECUCAO [EXECUCAO...] > scripts/ci/test-shards.json
Cada EXECUCAO e um .trx completo ou a pasta com os .trx das fatias de uma mesma execucao da CI; com mais de uma, usa a media.

O tempo de uma fatia NAO e a soma dos testes: cada colecao do xUnit ([Collection(...)]) executa um teste por vez, e as colecoes correm em paralelo. A fatia dura
o que durar a sua fila mais longa, entao o balanceamento e por fila. A duracao vai do inicio ao fim do teste, porque o campo "duration" nao inclui a preparacao
do banco de cada um.

A ultima fatia ("rest") executa as suas unidades E tudo que NAO esta listado em nenhuma fatia (filtro por negacao), entao um teste novo ou renomeado
cai nela em vez de se perder. A classe gigante PluggyFinancialIntegrationTests e dividida por metodo; as demais por classe.
"""
import collections, glob, json, os, re, sys, xml.etree.ElementTree as ET
from datetime import datetime

NS = '{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}'
RESERVE = 45  # segundos deixados livres em cada fila da ultima fatia: ela recolhe todo teste novo e, sem folga, e sempre a primeira a estourar o limite do step
BIG = 'Saldo360.Tests.Pluggy.PluggyFinancialIntegrationTests'
SOURCES = 'tests/Saldo360.Tests'
CLASS = re.compile(r'((?:^[ \t]*\[.*\][ \t]*\r?\n)*)^[ \t]*(?:public |internal |sealed |abstract |partial |static )*class[ \t]+(\w+)', re.M)

def collections_by_class():
    """Nome simples da classe de teste -> colecao do xUnit (classe sem [Collection] tem fila propria e fica de fora)."""
    found = {}
    for path in glob.glob(f'{SOURCES}/**/*.cs', recursive=True):
        if {'bin', 'obj'} & set(path.replace('\\', '/').split('/')):
            continue
        with open(path, encoding='utf-8-sig') as source:
            for attributes, name in CLASS.findall(source.read()):
                collection = re.search(r'\[Collection\(\s*"?(\w+)', attributes)
                if collection:
                    found[name] = collection[1]
    return found

def instant(text):
    return datetime.fromisoformat(re.sub(r'(\.\d{6})\d*', r'\1', text.replace('Z', '+00:00')))

def seconds_by_unit(run):
    units = collections.defaultdict(float)   # nome (classe ou classe.metodo) -> segundos
    for path in glob.glob(f'{run}/**/*.trx', recursive=True) if os.path.isdir(run) else [run]:
        for r in ET.parse(path).getroot().iter(NS + 'UnitTestResult'):
            if r.get('startTime') is None or r.get('outcome') == 'NotExecuted':
                continue
            name = r.get('testName').split('(')[0]
            cls = name.rsplit('.', 1)[0]
            units[name if cls == BIG else cls] += (instant(r.get('endTime')) - instant(r.get('startTime'))).total_seconds()
    return units

def main(n, runs):
    measured = collections.defaultdict(list)
    for run in runs:
        for name, seconds in seconds_by_unit(run).items():
            measured[name].append(seconds)
    units = {name: sum(values) / len(values) for name, values in measured.items()}
    lanes = collections_by_class()
    lane_of = lambda name: lanes.get((BIG if name.startswith(BIG + '.') else name).rsplit('.', 1)[1])
    shards = [{'lanes': collections.Counter(), 'include': []} for _ in range(n)]
    for name, seconds in sorted(units.items(), key=lambda kv: (-kv[1], kv[0])):
        lane = lane_of(name)
        reserve = lambda s: RESERVE if s is shards[-1] else 0
        # Primeiro a propria fila; no empate, a fatia com menos trabalho no total.
        target = min(shards, key=lambda s: (s['lanes'][lane] + reserve(s), sum(s['lanes'].values())))
        target['include'].append(name)
        target['lanes'][lane] += seconds
    out = {'generatedFrom': 'trx de execucao completa', 'totalSeconds': round(sum(units.values())),
           'shards': [{'include': sorted(s['include']), 'seconds': round(max(s['lanes'].values(), default=0)), 'rest': i == n - 1} for i, s in enumerate(shards)]}
    print(json.dumps(out, indent=1))

if __name__ == '__main__':
    if len(sys.argv) < 3 or not sys.argv[1].isdigit():
        sys.exit(__doc__)
    main(int(sys.argv[1]), sys.argv[2:])
