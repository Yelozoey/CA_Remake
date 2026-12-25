"""Build the small offline .NET lab without any binary, game asset or absolute local path."""
import argparse
import csv
import hashlib
import json
from pathlib import Path
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]


def sha(payload):
    return hashlib.sha256(payload).hexdigest()


def read(file):
    return file.read_text(encoding='utf-8-sig')


def export(evidence, target):
    hashes = {key: value.lower() for value,key in (line.split('  ',1)
              for line in read(evidence/'source.sha256').splitlines())}
    files = {}
    for name in ('BattleLoadout','BattleTrace','PendingActions','SnapshotWindow','PoseClock'):
        path = 'Assets/AuthorityFishNet/'+name+'.cs'
        raw = (ROOT/path).read_bytes()
        if sha(raw)!=hashes[path]:
            raise ValueError('Build and local source do not match: '+name)
        files['Runtime/'+name+'.cs']=raw
    for name in ('Lab.cs','RulesLab.csproj','README.md','NuGet.Config'):
        files[name]=(HERE/'RulesLab'/name).read_bytes()
    for name in ('Program.cs','Replay.cs'):
        files['Tests/'+name]=(HERE/'BloodstrikeRules'/name).read_bytes()
    files['Tests/PlaybackTests.cs']=(HERE/'PlaybackTests.cs.txt').read_bytes()
    for name in ('replay.csv','workshop.rows'):
        files['Examples/'+name]=(evidence/name).read_bytes()
    counts={row['test']:int(row['rows']) for row in csv.DictReader(read(evidence/'replay.csv').splitlines())}
    counts['workshop']=int(read(evidence/'workshop.rows'))
    data=json.loads(read(evidence/'data.json'))
    if (len(counts)!=data['network']['replayCases']+1 or
        sum(counts.values())!=data['network']['replayRows']+data['workshop']['journal']):
        raise ValueError('Replay index does not match the presentation.')
    for name, rows in counts.items():
        if not name.replace('-','').isalnum() or not name.isascii():
            raise ValueError('Invalid test identifier.')
        file=evidence/'rules'/(name+'.log')
        lines=read(file).splitlines()
        if len(lines)!=rows or not all(line.startswith('[CA Rules/1] ') for line in lines):
            raise ValueError('Mismatched log '+name)
        files['Examples/rules/'+file.name]=file.read_bytes()
    files['checksums.sha256']=''.join(sha(files[k])+'  '+k+'\n' for k in sorted(files)).encode()
    target.parent.mkdir(parents=True,exist_ok=True)
    with ZipFile(target, 'w') as archive:
        for name, payload in sorted(files.items()):
            info=ZipInfo('RulesLab/'+name)
            info.external_attr=0o100644<<16
            archive.writestr(info,payload,compress_type=ZIP_DEFLATED,compresslevel=9)
    print('Rules lab PASS',len(files),'files',len(counts),'traces',target.stat().st_size,'bytes')


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder',type=Path)
    args=parser.parse_args()
    export(args.folder/'Evidence',args.folder/'RulesLab.zip')
