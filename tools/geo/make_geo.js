const topo = require('topojson-client');
const land = require('world-atlas/land-110m.json');
const countries = require('world-atlas/countries-110m.json');
const fs = require('fs');
const L = topo.feature(land, land.objects.land);
const C = topo.feature(countries, countries.objects.countries);
function rings(geom){ const out=[]; if(!geom) return out; const polys = geom.type==='Polygon'?[geom.coordinates]:geom.type==='MultiPolygon'?geom.coordinates:[]; for(const p of polys) for(const r of p) out.push(r); return out; }
const res = { land: [], countries: [] };
function exteriors(geom){ const out=[]; if(!geom) return out; const polys = geom.type==="Polygon"?[geom.coordinates]:geom.type==="MultiPolygon"?geom.coordinates:[]; for(const p of polys) out.push(p[0]); return out; }
for (const f of L.features) for (const r of exteriors(f.geometry)) res.land.push(r);
for (const f of C.features) res.countries.push({ id: f.id, name: f.properties.name, rings: exteriors(f.geometry), polys: f.geometry ? (f.geometry.type==='Polygon'?[f.geometry.coordinates]:f.geometry.coordinates) : [] });
fs.writeFileSync(require('path').join(__dirname, 'geo.json'), JSON.stringify(res));
console.log(res.land.length, res.countries.length, res.land.reduce((a,r)=>a+r.length,0), res.countries.reduce((a,c)=>a+c.rings.reduce((b,r)=>b+r.length,0),0));
