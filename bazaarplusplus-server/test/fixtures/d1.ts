import { vi } from 'vitest';

export interface RecordedD1Query {
  sql: string;
  bindings: unknown[];
  result: D1Result;
}

export function recordD1(
  db: D1Database,
  options: { readonly includeFirst?: boolean } = {}
): RecordedD1Query[] {
  const queries: RecordedD1Query[] = [];
  const prepared = new WeakMap<
    D1PreparedStatement,
    Omit<RecordedD1Query, 'result'>
  >();
  const prepare = db.prepare.bind(db);
  const batch = db.batch.bind(db);

  function observe(
    statement: D1PreparedStatement,
    sql: string,
    bindings: unknown[]
  ) {
    const query = { sql, bindings };
    prepared.set(statement, query);
    const bind = statement.bind.bind(statement);
    const all = statement.all.bind(statement);
    const first = statement.first.bind(statement);
    vi.spyOn(statement, 'bind').mockImplementation((...values) =>
      observe(bind(...values), sql, values)
    );
    vi.spyOn(statement, 'all').mockImplementation(async <T>() => {
      const result = await all<T>();
      queries.push({ ...query, result });
      return result;
    });
    if (options.includeFirst) {
      vi.spyOn(statement, 'first').mockImplementation(async (col?: string) => {
        const value = col === undefined ? await first() : await first(col);
        queries.push({
          ...query,
          result: {
            results: value === null ? [] : [value],
            success: true,
            meta: {} as D1Result['meta']
          }
        });
        return value;
      });
    }
    return statement;
  }

  vi.spyOn(db, 'prepare').mockImplementation((sql) =>
    observe(prepare(sql), sql, [])
  );
  vi.spyOn(db, 'batch').mockImplementation(
    async <T>(statements: D1PreparedStatement[]) => {
      const results = await batch<T>(statements);
      statements.forEach((statement, index) => {
        const query = prepared.get(statement);
        if (query === undefined)
          throw new Error('D1 batch contains an unrecorded statement');
        queries.push({ ...query, result: results[index] });
      });
      return results;
    }
  );
  return queries;
}
