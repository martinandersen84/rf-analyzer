import json,sys,collections
d=json.load(open(sys.argv[1],encoding='utf-8'))
for k in ('violations','unconnected_items','schematic_parity'):
    v=d.get(k,[])
    print(k,len(v),dict(collections.Counter((x['type'],x['severity']) for x in v)))
for x in d['violations']+d.get('unconnected_items',[])+d.get('schematic_parity',[]):
    if x['type'] in ('lib_footprint_issues','lib_footprint_mismatch'): continue
    print('-',x['type'],x['severity'],'|',' ; '.join(i['description'][:55]+' @'+str(round(i['pos']['x']-100,2))+','+str(round(i['pos']['y']-100,2)) for i in x['items'][:2]))
