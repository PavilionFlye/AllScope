# The globe's world map (`res/geo.bin`)

`res/geo.bin` holds the country outlines the Globe view draws. It's built once from public data and
checked in, so a normal build doesn't need any of this.

- Outlines: [Natural Earth](https://www.naturalearthdata.com/) 1:110m (public domain), by way of the
  [world-atlas](https://github.com/topojson/world-atlas) package (ISC licence).
- Country codes: [pycountry](https://pypi.org/project/pycountry/) maps the ISO numeric ids to two-letter codes.
- A few small places the 1:110m map leaves out (Singapore, Hong Kong, Luxembourg, Malta…) are added
  as points, because servers often sit there.

To rebuild it:

```
cd tools/geo
npm install world-atlas@2 topojson-client@3
pip install pycountry
node make_geo.js        # writes geo.json next to it
python3 make_geo.py     # writes ../../res/geo.bin
```

Format (little-endian): `"AGEO"`, version (int32 = 1), land ring count, then rings; country count, then per
country its 2-letter code, name (byte length + UTF-8), middle point (int16 lon×100, int16 lat×100) and rings.
A ring is a point count (int32) followed by int16 lon×100, int16 lat×100 pairs. Only outer rings are kept.

Which country a server is in comes from somewhere else: DB-IP's free "IP to Country Lite" list
(CC BY 4.0, https://db-ip.com), which AllScope downloads itself the first time you open the globe
and you say yes. See `src/GeoIp.cs`.
