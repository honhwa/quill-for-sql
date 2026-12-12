// ADO.NET connection strings as the mssql extension and Azure Data Studio hand them over. Only what Quill
// needs to decide how to treat a connection is used here; a password is skipped over, never used.

export interface ConnectionStringInfo {
  server: string;
  database: string;
  integrated: boolean;
  sqlLogin: boolean;
  user?: string;
  authentication?: string;
}

/** The parts of an ADO.NET connection string Quill needs to know about (not the password). */
export function describeConnectionString(connectionString: string): ConnectionStringInfo {
  const values = parseConnectionString(connectionString);
  const get = (...names: string[]) => names.map((n) => values.get(n)).find((v) => v !== undefined);
  const integrated = /^(true|yes|sspi)$/i.test(get('integrated security', 'trusted_connection') ?? '');
  const authentication = get('authentication');
  const user = get('user id', 'uid', 'user', 'user name');
  const sqlLogin = !integrated && !!user && (!authentication || /^sql ?password$/i.test(authentication));
  return {
    server: get('data source', 'server', 'address', 'addr', 'network address') ?? '',
    database: get('initial catalog', 'database') ?? '',
    integrated,
    sqlLogin,
    user: integrated ? undefined : user,
    authentication,
  };
}

/** key=value;... with "quoted" or 'quoted' values (a doubled quote inside is one quote). Keys are lower-cased. */
export function parseConnectionString(connectionString: string): Map<string, string> {
  const result = new Map<string, string>();
  const s = connectionString;
  let i = 0;
  while (i < s.length) {
    const eq = s.indexOf('=', i);
    if (eq < 0) break;
    const name = s.slice(i, eq).replace(/^[\s;]+/, '').trim().toLowerCase().replace(/\s+/g, ' ');
    i = eq + 1;
    while (i < s.length && s[i] === ' ') i++;
    let value = '';
    const quote = s[i];
    if (quote === '"' || quote === "'") {
      i++;
      while (i < s.length) {
        if (s[i] === quote) {
          if (s[i + 1] === quote) {
            value += quote;
            i += 2;
            continue;
          }
          i++;
          break;
        }
        value += s[i++];
      }
      const semi = s.indexOf(';', i);
      i = semi < 0 ? s.length : semi + 1;
    } else {
      const semi = s.indexOf(';', i);
      value = s.slice(i, semi < 0 ? s.length : semi).trim();
      i = semi < 0 ? s.length : semi + 1;
    }
    if (name) result.set(name, value);
  }
  return result;
}
