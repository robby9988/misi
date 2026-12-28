/** Browser roster entry for the shared Host plugin. */
export type * from '@deepseek-ai/dsh-host-connection'
export {
  name, inject, Config, apply,
  Peer, RpcId, transportError, CONNECT_PATH,
  API_PATH, ConnectionAuthentication, HostConnectionService, clientRequestSchema,
  rpcErrorSchema, rpcIdSchema, rpcMessageSchema, rpcResultSchema,
  serverResponseSchema,
} from '@deepseek-ai/dsh-host-connection'
