type Binding = { fetch(request: Request): Promise<Response> };
type Env = { ACCOUNT_API: Binding; ASSETS: Binding };

export default {
  fetch(request: Request, env: Env) {
    const { pathname } = new URL(request.url);
    const binding = pathname.startsWith('/api/') ? env.ACCOUNT_API : env.ASSETS;
    return binding.fetch(request);
  }
};
