import json, os, struct, pycountry, math
HERE = os.path.dirname(os.path.abspath(__file__))
g = json.load(open(os.path.join(HERE, 'geo.json')))
def alpha2(c):
    if not c.get('id'):
        return {'Kosovo':'XK','N. Cyprus':'CY','Somaliland':'SO'}.get(c['name'])
    try: return pycountry.countries.get(numeric=str(c.get('id')).zfill(3)).alpha_2
    except Exception: return None
def poly_centroid(poly):
    r = poly[0]; a=cx=cy=0
    for i in range(len(r)-1):
        x0,y0=r[i]; x1,y1=r[i+1]; f=x0*y1-x1*y0; a+=f; cx+=(x0+x1)*f; cy+=(y0+y1)*f
    if abs(a) < 1e-9: return r[0][0], r[0][1], 0
    return cx/(3*a), cy/(3*a), abs(a)/2
out = bytearray(b'AGEO'); out += struct.pack('<i', 1)
def ring(r):
    b = bytearray(struct.pack('<i', len(r)))
    for lon,lat in r: b += struct.pack('<hh', int(round(lon*100)), int(round(lat*100)))
    return b
out += struct.pack('<i', len(g['land']))
for r in g['land']: out += ring(r)
cs = []
seen = set()
for c in g['countries']:
    a2 = alpha2(c)
    if not a2: print('skip', c['name'], c['id']); continue
    best = max((poly_centroid(p) for p in c['polys']), key=lambda t: t[2], default=None)
    if best is None: continue
    lon, lat = best[0], best[1]
    fix = {'RU':(96.0,62.0),'FJ':(178.0,-17.8),'US':(-98.5,39.5),'NZ':(172.5,-41.5),'KI':(173.0,1.4)}
    if a2 in fix: lon, lat = fix[a2]
    if lon > 180 or lon < -180 or abs(lat) > 90: print('odd', a2, lon, lat)
    cs.append((a2, c['name'], lon, lat, c['rings'])); seen.add(a2)
# small places the 1:110m map leaves out (commonly hosting servers or IP ranges)
extra = {'SG':('Singapore',103.82,1.35),'HK':('Hong Kong',114.17,22.32),'MO':('Macao',113.55,22.17),'LU':('Luxembourg',6.13,49.82),'MT':('Malta',14.45,35.9),
 'BH':('Bahrain',50.56,26.07),'MC':('Monaco',7.42,43.74),'LI':('Liechtenstein',9.55,47.17),'AD':('Andorra',1.52,42.55),'SM':('San Marino',12.46,43.94),
 'VA':('Vatican City',12.45,41.9),'BB':('Barbados',-59.54,13.19),'BM':('Bermuda',-64.75,32.3),'KY':('Cayman Islands',-81.25,19.31),'MU':('Mauritius',57.55,-20.35),
 'MV':('Maldives',73.22,3.2),'SC':('Seychelles',55.49,-4.68),'GI':('Gibraltar',-5.35,36.14),'IM':('Isle of Man',-4.55,54.24),'JE':('Jersey',-2.13,49.21),
 'GG':('Guernsey',-2.58,49.45),'FO':('Faroe Islands',-6.91,61.89),'AW':('Aruba',-69.97,12.52),'CW':('Curaçao',-68.99,12.17),'LC':('Saint Lucia',-60.98,13.91),
 'AG':('Antigua and Barbuda',-61.8,17.08),'GD':('Grenada',-61.68,12.12),'VC':('St Vincent',-61.2,13.25),'KN':('St Kitts and Nevis',-62.78,17.36),'DM':('Dominica',-61.37,15.41),
 'TO':('Tonga',-175.2,-21.18),'WS':('Samoa',-172.1,-13.76),'KI':('Kiribati',173.0,1.4),'PW':('Palau',134.58,7.51),'MH':('Marshall Islands',171.18,7.13),
 'FM':('Micronesia',158.2,6.92),'NR':('Nauru',166.93,-0.52),'TV':('Tuvalu',179.2,-8.52),'CV':('Cape Verde',-23.6,15.12),'ST':('São Tomé and Príncipe',6.61,0.19),
 'KM':('Comoros',43.87,-11.88),'AI':('Anguilla',-63.07,18.22),'VG':('British Virgin Islands',-64.62,18.42),'VI':('US Virgin Islands',-64.9,18.34),'GU':('Guam',144.79,13.44),
 'AS':('American Samoa',-170.7,-14.27),'MP':('Northern Mariana Islands',145.67,15.1),'PF':('French Polynesia',-149.41,-17.68),'RE':('Réunion',55.54,-21.12),
 'GP':('Guadeloupe',-61.55,16.25),'MQ':('Martinique',-61.02,14.64),'YT':('Mayotte',45.17,-12.83),'GF':('French Guiana',-53.13,3.93),'PR':('Puerto Rico',-66.59,18.22),
 'BN':('Brunei',114.73,4.54),'BS':('Bahamas',-77.4,25.03),'TT':('Trinidad and Tobago',-61.22,10.69),'CY':('Cyprus',33.43,35.13),'QA':('Qatar',51.18,25.35),'SX':('Sint Maarten',-63.05,18.04),'BQ':('Caribbean Netherlands',-68.26,12.18)}
for k,(n,lon,lat) in extra.items():
    if k in seen: continue
    cs.append((k, n, lon, lat, [])); seen.add(k)
out += struct.pack('<i', len(cs))
for a2,n,lon,lat,rs in cs:
    nb = n.encode('utf-8')
    out += a2.encode('ascii') + struct.pack('<B', len(nb)) + nb + struct.pack('<hhi', int(round(lon*100)), int(round(lat*100)), len(rs))
    for r in rs: out += ring(r)
open(os.path.join(HERE, '..', '..', 'res', 'geo.bin'), 'wb').write(out)
print(len(out), 'bytes', len(cs), 'countries')
# check a few centroids
for a2,n,lon,lat,rs in cs:
    if a2 in ('US','FR','RU','NO','DE','JP','CA','AU','IE','NL'): print(a2, n, round(lon,1), round(lat,1))
