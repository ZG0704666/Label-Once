import json
import sys
import subprocess
from pathlib import Path
from PIL import Image
import pytest
from studio.service import StudioService
from studio.domain import read_json, save_json

PYTHON_ROOT = Path(__file__).resolve().parents[1]


@pytest.fixture
def service(tmp_path, monkeypatch):
    from studio import config, service as module
    monkeypatch.setattr(config, 'CONFIG_ROOT', tmp_path/'config')
    monkeypatch.setattr(module, 'CONFIG_ROOT', tmp_path/'config')
    s=StudioService()
    s.dispatch('project.open', {'path':str(tmp_path/'中文 空格项目')})
    s.dispatch('classes.save', {'names':['目标']})
    yield s
    s.close()


def test_raw_exif_save_confirm_and_compatibility(service,tmp_path):
    source=tmp_path/'竖拍.jpg'
    exif=Image.Exif();exif[274]=6
    Image.new('RGB',(200,100),'red').save(source,exif=exif)
    result=service.dispatch('images.import',{'paths':[str(source)]})
    name=result['names'][0]
    image=service.dispatch('annotation.load',{'name':name})
    assert (image['width'],image['height'],image['orientation'])==(200,100,6)
    with Image.open(image['path']) as raw:
        assert raw.size==(200,100) and not raw.getexif().get(274)
    box=dict(cls=0,x1=.1,y1=.2,x2=.5,y2=.7,polygons=[[[.1,.2],[.5,.2],[.5,.7]]])
    service.dispatch('annotation.save',{'name':name,'boxes':[box],'confirm':True})
    assert service.snapshot()['images'][0]['status']=='confirmed'
    loaded=service.project.labels.load(Path(name).stem)[0]
    assert loaded.polygons==box['polygons']
    box['x2']=.6
    service.dispatch('annotation.save',{'name':name,'boxes':[box]})
    assert service.snapshot()['images'][0]['status']=='pending'


def test_images_list_paginates_and_snapshot_can_omit_image_rows(service, tmp_path):
    for name in ('page-a.png', 'page-b.png', 'page-c.png'):
        Image.new('RGB', (8, 8)).save(tmp_path/name)
    service.dispatch('images.import', {'paths': [str(tmp_path/name) for name in ('page-a.png', 'page-b.png', 'page-c.png')]})

    first = service.dispatch('images.list', {'offset': 0, 'limit': 2})
    second = service.dispatch('images.list', {'offset': 2, 'limit': 2})
    summary = service.dispatch('project.snapshot', {'include_images': False})

    assert first['total'] == second['total'] == 3
    assert len(first['images']) == 2 and len(second['images']) == 1
    assert summary['images'] == [] and summary['stats'] == {'total': 3}
    with pytest.raises(ValueError):
        service.dispatch('images.list', {'offset': -1, 'limit': 2})
    with pytest.raises(ValueError):
        service.dispatch('images.list', {'offset': 0, 'limit': 1001})


def test_failed_save_never_confirms(service,monkeypatch):
    Image.new('RGB',(20,30)).save(service.project.images/'a.png')
    def fail(*args):raise OSError('模拟磁盘写入失败')
    monkeypatch.setattr(service.project.labels,'save',fail)
    with pytest.raises(OSError):service.dispatch('annotation.save',{'name':'a.png','boxes':[],'confirm':True})
    assert service.snapshot()['images'][0]['status']=='legacy'


def test_annotation_draft_save_and_recovery_flow(service, tmp_path):
    source = tmp_path/'草稿图.png'
    Image.new('RGB',(20,10)).save(source)
    name = service.dispatch('images.import',{'paths':[str(source)]})['names'][0]
    loaded = service.dispatch('annotation.load',{'name':name})
    assert loaded['has_draft'] is False
    box = dict(cls=0,x1=.1,y1=.2,x2=.5,y2=.7)
    draft = service.dispatch('annotation.draft.save',{'name':name,'boxes':[box]})
    assert draft['saved'] is True
    loaded = service.dispatch('annotation.load',{'name':name})
    assert loaded['has_draft'] is True and [b['cls'] for b in loaded['boxes']]==[0]
    revision = loaded['revision']
    box['x2'] = .6
    draft = service.dispatch('annotation.draft.save',{'name':name,'boxes':[box]})
    assert draft['saved'] is True and draft['revision']==revision+1
    service.dispatch('review.confirm',{'names':[name]})
    assert service.dispatch('annotation.load',{'name':name})['has_draft'] is False
    # 确认后草稿保存被守卫
    assert service.dispatch('annotation.draft.save',{'name':name,'boxes':[]})['saved'] is False


def test_draft_revision_conflict_preserves_newer_geometry(service):
    Image.new('RGB',(20,10)).save(service.project.images/'draft.png')
    saved = service.dispatch('annotation.draft.save',dict(name='draft.png', boxes=[], expected_revision=0))
    with pytest.raises(ValueError):
        service.dispatch('annotation.draft.save',dict(name='draft.png', boxes=[dict(cls=0,x1=.1,y1=.1,x2=.5,y2=.5)], expected_revision=0))
    loaded = service.dispatch('annotation.load',dict(name='draft.png'))
    assert loaded['revision'] == saved['revision']
    assert loaded['boxes'] == []


def test_sweep_keeps_missing_and_changed_confirmed_empty_samples_for_review(service):
    Image.new('RGB',(20,10)).save(service.project.images/'missing.png')
    Image.new('RGB',(20,10)).save(service.project.images/'changed.png')
    service.dispatch('annotation.save',dict(name='changed.png', boxes=[dict(cls=0,x1=.1,y1=.1,x2=.5,y2=.5)], confirm=True))
    service.dispatch('annotation.save',dict(name='changed.png', boxes=[]))
    result = service.dispatch('review.sweep',dict(names=['missing.png', 'changed.png']))
    assert result['confirmed'] == []
    assert {row['name']:row['reason'] for row in result['reviewing']} == {'missing.png':'missing_label', 'changed.png':'stale'}


def test_review_sweep_auto_confirms_safe_samples(service, tmp_path):
    from studio.domain import Box
    def imp(stem):
        src = tmp_path/(stem+'.png')
        Image.new('RGB',(10,10)).save(src)
        return service.dispatch('images.import',{'paths':[str(src)]})['names'][0]
    safe, changed, unknown = imp('安全空'), imp('需人工'), imp('未知类')
    service.dispatch('annotation.save',{'name':safe,'boxes':[]})
    service.dispatch('annotation.save',{'name':changed,'boxes':[dict(cls=0,x1=.1,y1=.1,x2=.5,y2=.5)]})
    service.project.labels.save(Path(unknown).stem, [Box(9,.1,.1,.5,.5)])
    result = service.dispatch('review.sweep',{'names':[safe, changed, unknown]})
    assert result['confirmed']==[safe]
    assert {x['name'] for x in result['reviewing']}=={changed, unknown}
    statuses = {i['name']:i['status'] for i in service.snapshot()['images']}
    assert statuses[safe]=='confirmed' and statuses[changed]=='pending' and statuses[unknown]=='pending'
    with pytest.raises(ValueError):
        service.dispatch('review.sweep', {'names': ['../outside.png']})


def test_review_sweep_preview_does_not_confirm_safe_negative_samples(service, tmp_path):
    source = tmp_path/'preview-negative.png'
    Image.new('RGB', (10, 10)).save(source)
    name = service.dispatch('images.import', {'paths': [str(source)]})['names'][0]
    service.dispatch('annotation.save', {'name': name, 'boxes': []})

    preview = service.dispatch('review.sweep.preview', {'names': [name]})

    assert preview['confirmed'] == [name]
    assert preview['reviewing'] == []
    assert service.snapshot()['images'][0]['status'] == 'pending'


def test_review_unconfirm_returns_sweep_result_to_pending_without_changing_label(service, tmp_path):
    source = tmp_path/'undo-negative.png'
    Image.new('RGB', (10, 10)).save(source)
    name = service.dispatch('images.import', {'paths': [str(source)]})['names'][0]
    service.dispatch('annotation.save', {'name': name, 'boxes': []})
    service.dispatch('review.sweep', {'names': [name]})
    label = service.project.labels.folder/'undo-negative.txt'
    before = label.read_bytes()

    result = service.dispatch('review.unconfirm', {'names': [name]})

    assert result['unconfirmed'] == [name]
    assert label.read_bytes() == before
    assert service.snapshot()['images'][0]['status'] == 'pending'


def test_task_start_train_auto_activates_dataset_version(service, tmp_path, monkeypatch):
    from studio.dataset import DatasetStore
    source = tmp_path/'版本图.png'
    Image.new('RGB',(10,10)).save(source)
    name = service.dispatch('images.import',{'paths':[str(source)]})['names'][0]
    service.dispatch('annotation.save',{'name':name,'boxes':[],'confirm':True})
    store = DatasetStore(service.project)
    version = store.create()
    assert store.active()==version
    save_json(store.root/'active.json',{'version':''})
    started=[]
    monkeypatch.setattr(service.tasks,'start',lambda t: started.append(t))
    service.dispatch('task.start', dict(kind='train', project=str(service.project.root), options=dict(dataset_version=version)))
    assert store.active()==version
    assert started and started[0]['dataset_version']==version


def test_stale_project_and_unsafe_name(service):
    with pytest.raises(ValueError):service.dispatch('annotation.load',{'name':'../x.jpg'})
    with pytest.raises(ValueError):service.dispatch('images.trash',{'project':'other-project','names':[]})


def test_lightweight_frozen_backend_blocks_ai_rpc_with_actionable_error(tmp_path, monkeypatch):
    import sys
    from studio import config
    from studio.service import StudioService
    monkeypatch.setattr(sys, 'frozen', True, raising=False)
    monkeypatch.setattr(config, 'APP_ROOT', tmp_path)
    (tmp_path/'build-profile.txt').write_text('lightweight', encoding='ascii')
    with pytest.raises(RuntimeError, match='设置中安装 AI 组件'):
        StudioService._require_ai_runtime()
    (tmp_path/'build-profile.txt').write_text('full', encoding='ascii')
    StudioService._require_ai_runtime()


def test_protocol_utf8_errors_and_no_qt(tmp_path):
    messages=[{'version':1,'id':'中文','method':'hello','params':{}},
              {'version':99,'id':'bad','method':'hello','params':{}},
              {'version':1,'id':'missing','method':'does-not-exist','params':{}}]
    proc=subprocess.run([sys.executable,'-X','utf8','-m','studio.bridge'],input=''.join(json.dumps(x,ensure_ascii=False)+'\n' for x in messages),text=True,encoding='utf-8',capture_output=True,timeout=30,cwd=PYTHON_ROOT)
    assert proc.returncode==0,proc.stderr
    rows=[json.loads(x) for x in proc.stdout.splitlines()]
    assert rows[0]['id']=='中文' and rows[0]['result']['protocol']==1
    assert rows[1]['error']['code']=='ValueError' and rows[2]['error']
    code="import studio.bridge,sys;assert not any(x.startswith(('PyQt','PySide')) for x in sys.modules)"
    subprocess.run([sys.executable,'-c',code],check=True,timeout=30,cwd=PYTHON_ROOT)


def test_headless_worker_error_cancel_and_single_task(service):
    from studio.processes import ProcessManager
    events=[];manager=ProcessManager(events.append)
    task=dict(kind='inspect_images',project=str(service.project.root),run=str(service.project.new_run('inspect_images')))
    manager.start(task)
    with pytest.raises(RuntimeError):manager.start(task)
    manager.thread.join(30)
    assert not manager.busy and any(e['event']=='result' for e in events)
    assert read_json(Path(task['run'])/'result.json')=={'bad':[]}
    broken=dict(task,kind='nonexistent',run=str(service.project.new_run('broken')))
    manager.start(broken);manager.thread.join(30)
    assert any(e['event']=='error' for e in events)


def test_invalid_classes_preserve_labels_and_legacy_preset(service):
    service.project.labels.save('sample', [])
    before=(service.project.labels.folder/'sample.txt').read_bytes()
    with pytest.raises(ValueError):service.dispatch('classes.save',{'names':['duplicate','duplicate']})
    assert service.project.labels.classes==['目标']
    assert (service.project.labels.folder/'sample.txt').read_bytes()==before
    save_json(service.project.config/'train_preset.json',dict(epochs=3,batch=2,lr=.002,imgsz=320,augmentation={'mosaic':False},advanced={'params':{'patience':7}}))
    result=service.dispatch('preset.get',{})
    assert result['epochs']==3 and result['lr0']==.002 and result['mosaic']==0 and result['patience']==7


def test_supervisor_force_stop_and_broken_event(service,monkeypatch):
    import studio.processes as module
    real_popen=subprocess.Popen
    def sleeper(*args,**kwargs):
        return real_popen([sys.executable,'-c','import time;time.sleep(60)'],**kwargs)
    monkeypatch.setattr(module.subprocess,'Popen',sleeper)
    events=[];manager=module.ProcessManager(events.append)
    task=dict(kind='inspect_images',project=str(service.project.root),run=str(service.project.new_run('cancel')))
    # Restore Popen before taskkill uses subprocess.run internally.
    manager.start(task);monkeypatch.setattr(module.subprocess,'Popen',real_popen)
    manager.cancel(True);manager.thread.join(15)
    assert not manager.busy and manager.process.poll() is not None
    assert events[-1]['event']=='finished'
    monkeypatch.setattr(module.subprocess,'Popen',sleeper)
    task['run']=str(service.project.new_run('bad_events'))
    manager.start(task);monkeypatch.setattr(module.subprocess,'Popen',real_popen)
    phase2=len(events)
    (Path(task['run'])/'events.jsonl').write_text('broken json\n',encoding='utf-8')
    import time as _time;_time.sleep(0.5)
    # 新语义：坏行只跳过并记账，监督线程不崩、busy 不误清、无 error 误报（第一阶段强杀的 error 不计入）。
    assert manager.busy and manager.process.poll() is None
    assert not any(e.get('event')=='error' for e in events[phase2:] if isinstance(e,dict))
    assert any((isinstance(e,str) and '无法解析' in e)
               or (isinstance(e,dict) and e.get('event')=='log' and '无法解析' in str(e.get('data')))
               for e in events[phase2:])
    manager.cancel(True);manager.thread.join(15)
    assert not manager.busy and manager.process.poll() is not None
    assert events[-1]['event']=='finished'


@pytest.mark.parametrize('mode', ['system', 'light', 'dark'])
def test_theme_preference_roundtrips_without_changing_project(service, mode):
    project = service.project.root
    preferences = dict(theme_mode=mode, acrylic=False, show_home=True, ai_download_source='ModelScope')
    saved = service.dispatch('settings.save', {'preferences': preferences})
    hello = service.dispatch('hello', {})
    assert saved['sam_imgsz'] % 32 == 0
    assert hello['protocol'] == 1
    assert hello['preferences'] == preferences
    assert service.project.root == project
