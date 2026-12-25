"""Build a single-file, network-independent presentation using measured data and local codecs."""
import argparse
import base64
import hashlib
import json
from pathlib import Path
import textwrap
from export_bloodstrike_rules import export as export_lab

SCRIPTS = Path(__file__).resolve().parent
ROOT = SCRIPTS.parents[1]
THEME = SCRIPTS / 'BloodstrikeShowcase'
SOURCE = [
    (0, '每帧输入采集', 'PilotMovementReview', 'internal void SampleDirectFrame()', 'private void UpdateMovementReview()',
     'FishNet 收发前和 Unity Update 都可以触发输入采集。同一帧先到的入口处理一次，避免重复消费边沿事件。'),
    (0, '手部模型复用', 'PilotViewWeapon', 'int index = item switch', 'private HandRig CreateHandRig(',
     '在当前角色的两个槽位里惰性创建模型，绑定对应的动画、手部与动态网格。切换后采样一次，避免沿用上次的换弹姿势。'),
    (0, '异步读取画面', 'BloodstrikeFrameRecorder', 'internal void Capture(', '// The Unity 6 EncodeArrayToJPG',
     '开发版用五个固定缓冲区异步读取 GPU 数据，按提交顺序移交后台线程。游戏运行中没有可用缓冲时记录一次丢帧，结束采集时再等待未完成的请求。'),
    (1, '输入编解码', 'BloodstrikeInputCodec', 'public static void WriteMoveCommand(', 'public static MoveCommand ReadMoveCommand(',
     '移动按钮占低三位，方向编码占四位，最高位标记开火请求。非预设轴值保留两个浮点数。模拟步序号由 FishNet 管理。'),
    (1, '预测与权威校正', 'BloodstrikePlayer', '[Replicate]', 'private void LateUpdate()',
     '客户端与服务端调用相同移动逻辑。服务端保留这一步移动前的视点，只有它能执行战斗结算。拥有者收到校正状态后，由 FishNet 重放尚未确认的输入。'),
    (1, '自适应插值', 'PoseClock', 'internal double Sample(', None,
     '播放位置按渲染帧推进，缓冲变化时调节播放速度。返回值不超过已收到的最新快照，也不把已显示的时间往回拨。'),
    (1, '状态去重', 'BloodstrikeCombat', 'private bool ApplyCombat(', 'if (newLife || inactive)',
     '快速通知和可靠同步共用此入口。只有版本更新的完整状态可以触发 HUD 与第一人称反馈。下面截取入口部分。'),
    (2, '动作准入', 'BattleLoadout', 'internal ActionDecision Offer(', 'internal bool CommitBuffered(',
     '检查生命代次、槽位版本和请求序号。最多缓存一条略早的请求，仍按服务端冷却截止步结算。'),
    (2, '切换与换弹', 'BattleLoadout', 'internal ActionDecision Select(', 'private ActionDecision Resolve(',
     '换弹开始只设置阶段和截止步。切到另一槽位会进入新的切换阶段，只有仍处在换弹阶段并到达截止步才转移弹药。'),
    (2, '历史时间校验', 'SnapshotWindow', 'internal static HistoryDecision CheckReference(', None,
     '先验证目标和快照跨度，再用服务端保存的两个发布时间还原画面时刻。跨越重生、时间异常或超过 200 ms 都无法使用历史。'),
    (2, '战斗状态下发', 'BloodstrikeCombat', 'private void PublishCombat()', 'private void TickServerCombat(',
     '将最新完整战斗状态存入可靠 SyncVar。弹药、受击、换弹或切换变化时，追加一份同版本的非可靠通知。')
]


def excerpts(hashes):
    results = []
    for topic, name, key, start, end, why in SOURCE:
        directory = 'AuthorityPilot' if key.startswith('Pilot') else 'AuthorityFishNet'
        relative = f'Assets/{directory}/{key}.cs'
        source = ROOT / relative
        if hashes and hashlib.sha256(source.read_bytes()).hexdigest() != hashes[relative]:
            raise ValueError(f'Source changed after player build: {relative}')
        lines = source.read_text(encoding='utf-8-sig').splitlines()
        first = next(i for i, line in enumerate(lines) if start in line)
        if end is None:
            last = max(i for i, line in enumerate(lines) if line == '        }') + 1
        else:
            last = next(i for i, line in enumerate(lines) if i>first and end in line)
        code = textwrap.dedent('\n'.join(lines[first:last])).rstrip()
        results.append(dict(topic=topic, name=name, path=relative, line=first+1, code=code, why=why))
    return results



def inventory(folder, data):
    """Trace just the local player's simulation, including quantities hidden during slot changes."""
    logs = (folder / 'rules' / 'workshop.log').read_text(encoding='utf-8-sig').splitlines()
    if len(logs) != data['workshop']['journal']:
        raise ValueError('Workshop trace length mismatch')
    trace = []
    for line, body in enumerate(logs, 1):
        if not body.startswith('[CA Rules/1] '):
            raise ValueError(f'Unexpected workshop format at {line}')
        op, snapshot = (x.split(',') for x in body[13:].split('|'))
        if len(op) != 10 or len(snapshot) != 16 or op[2] != '30':
            raise ValueError('Unknown action format or simulation rate')
        trace.append(dict(line=line, actor=int(op[0]), ordinal=int(op[1]), tick=int(op[3]),
                          op=op[4], request=int(op[7]), decision=op[9], slot=int(snapshot[1]),
                          selection=int(snapshot[2]), phase=snapshot[3], ready=int(snapshot[4]),
                          a=list(map(int,snapshot[5:7])), b=list(map(int,snapshot[7:9])),
                          fires=int(snapshot[9]), resolved=int(snapshot[10]), raw=body))
    owners = {r['actor'] for r in trace if r['op'] == 'offer'}
    if len(owners) != 1:
        raise ValueError('The workshop must contain exactly one shooter.')
    rows = [r for r in trace if r['actor'] in owners]
    if [r['ordinal'] for r in rows] != list(range(1,len(rows)+1)):
        raise ValueError('Missing or duplicate rule event')
    events = data['workshop']['events']
    index = {}
    for row in rows:
        if row['op'] == 'select':
            ack = next(e for e in events if e['event']=='select_ack' and e['selection']==row['selection'])
            if ack['slot'] != row['slot'] or [ack['clip'],ack['reserve']] != row['a' if row['slot']==11 else 'b']:
                raise ValueError('Selected inventory does not match client')
            row['ack'] = ack['ms']
        elif row['op'] in ('offer','commit') and row['decision']=='Accepted':
            ack = next(e for e in events if e['event']=='receipt' and e['request']==row['resolved'])
            if row['a'] != [ack['clip'],ack['reserve']]:
                raise ValueError('Confirmed inventory mismatch')
            row['ack'] = ack['ms']
        elif row['op']=='reload' and row['decision']=='Accepted':
            index.setdefault('begins', []).append(row['ordinal'])
            row['ack'] = [e['ms'] for e in events if e['event']=='reload_begin'][len(index['begins'])-1]
        if row['ordinal']>1:
            prev=rows[row['ordinal']-2]
            if prev['phase']=='Reloading':
                if row['op']=='select' and row['tick']<prev['ready'] and row['a']==prev['a']:
                    index['cancel']=row['ordinal']
                if row['op']=='advance' and row['tick']>=prev['ready'] and sum(row['a'])==sum(prev['a']):
                    index['complete']=row['ordinal']
                    ack=next(e for e in events if e['event']=='reload_finish')
                    if row['a'] != [ack['clip'],ack['reserve']] or row['a'][0]-prev['a'][0]!=3:
                        raise ValueError('Reload transfer mismatch')
                    row['ack']=ack['ms']
    if not (len(index.get('begins',[]))==2 and index['begins'][0]<index['cancel']<index['begins'][1]<index['complete']):
        raise ValueError('Expected an interrupted reload and one completed reload')
    index['steps']=rows
    return index


def safe(obj):
    return json.dumps(obj, ensure_ascii=False, allow_nan=False, separators=(',', ':')).replace('<', '\\u003c')


def build(folder, output, short, long):
    def template(name):
        return (THEME / name).read_text(encoding='utf-8-sig')
    data = json.loads((folder / 'data.json').read_text(encoding='utf-8-sig'))
    data['inventory'] = inventory(folder, data)
    hashes = {}
    for text in (folder / 'source.sha256').read_text(encoding='utf-8-sig').splitlines():
        hash_value,path=text.split('  ', 1)
        hashes[path]=hash_value.lower()
    if not hashes:
        raise ValueError('Empty source manifest')
    text=template('index.html').replace('__CSS__',template('showcase.css')).replace('__JS__',template('showcase.js'))
    text=text.replace('__DATA__',safe(data)).replace('__SOURCES__',safe(excerpts(hashes)))
    lab=output.parent/'RulesLab.zip'
    export_lab(folder,lab)
    text=text.replace('__LAB__',base64.b64encode(lab.read_bytes()).decode('ascii'))
    text=text.replace('__LABSIZE__',str(round(lab.stat().st_size/1024)))
    for marker, path in (('__MAIN__',short), ('__LONG__', long)):
        binary = path.read_bytes()
        if binary[4:8] != b'ftyp' or len(binary)<100000:
            raise ValueError(f'Invalid video {path}')
        text=text.replace(marker,base64.b64encode(binary).decode('ascii'))
    output.parent.mkdir(parents=True,exist_ok=True)
    output.write_text(text, encoding='utf-8', newline='\n')
    print('Showcase written', output.name, output.stat().st_size)


if __name__ == '__main__':
    args=argparse.ArgumentParser(description=__doc__)
    args.add_argument('directory', type=Path)
    p=args.parse_args().directory
    build(p/'Evidence',p/'index.html',p/'Workshop.mp4',p/'Network.mp4')
