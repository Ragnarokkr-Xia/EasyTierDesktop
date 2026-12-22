/**
 * @file easytier_ffi.h
 * @brief Reference C ABI for the EasyTier FFI library, version 2.7.1.
 *
 * Reconstructed from the authoritative EasyTier upstream tag v2.7.1
 * (commit 0d9c52b169dc2112687ddefcf571cd01d383193c), files under
 * easytier-contrib/easytier-ffi/src/ (lib.rs, config_server.rs, types.rs,
 * instance_api.rs, json_rpc.rs, error.rs), and cross-checked against the
 * EasyTier 2.6.4 header from qteasytier/qtet-daemon for unchanged functions.
 *
 * This header is a comment-only reference for the managed P/Invoke layer.
 * It is not compiled by the C# projects.
 *
 * ABI notes:
 * - All functions use the C ABI (extern "C", cdecl).
 * - All string parameters and returned strings are UTF-8.
 * - Every string allocated by the library (get_error_msg output,
 *   call_json_rpc response, KeyValuePair key/value from list_instance and
 *   collect_network_infos) must be released exactly once with free_string().
 * - A null string pointer may be passed to free_string() and has no effect.
 * - get_error_msg returns the last error on a thread-local buffer; call it on
 *   the same thread as the failing FFI call. Callback errors are included
 *   from a global slot.
 * - The config-server event callback must never call back into this library:
 *   re-entrant calls from the callback thread are rejected.
 * - event_json is valid only for the duration of the callback; copy it
 *   synchronously if it must be retained.
 * - v2.7.1 exports no version symbol; the managed layer reports the pinned
 *   library version ("2.7.1") when loaded and "unavailable" otherwise.
 * - The optional data-plane API (compiled with the ffi-dataplane feature) is
 *   intentionally not declared here; this application does not use it.
 */

#ifndef EASYTIER_FFI_H
#define EASYTIER_FFI_H

#ifdef __cplusplus
extern "C" {
#endif

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/**
 * @brief Key/value pair returned by list_instance and collect_network_infos.
 *
 * Layout is repr(C): two pointers in key, value order.
 * Both strings are allocated by the library and must be released with
 * free_string().
 */
typedef struct KeyValuePair {
    const char* key;   /** Instance name (allocated, free with free_string) */
    const char* value; /** Instance ID or running-info JSON (allocated) */
} KeyValuePair;

/**
 * @brief Config-server event callback.
 *
 * @param event_json Event JSON, e.g.
 *   {"event":"run_network_instance"|"delete_network_instance","success":true,
 *    "instance_id":"<uuid>","instance_name":"...","network_name":"...",
 *    "error":null}
 *   Valid only during the callback invocation.
 * @param user_data Opaque pointer supplied to start_config_server_client.
 */
typedef void (*ConfigServerEventCallback)(const char* event_json, void* user_data);

/**
 * @brief Validate a TOML network config string.
 *
 * Only parses and validates the config; does not start an instance or change
 * global FFI state.
 *
 * @return 0 on success, -1 on failure (call get_error_msg on the same thread).
 */
int parse_config(const char* cfg_str);

/**
 * @brief Start one local EasyTier network instance from a TOML config string.
 *
 * The config's instance_name must be unique among instances started through
 * this FFI layer. Mutually exclusive with execution inside a config-server
 * event callback.
 *
 * @return 0 after the instance is started and registered in the FFI name
 *         cache, -1 on failure (call get_error_msg on the same thread).
 */
int run_network_instance(const char* cfg_str);

/**
 * @brief Keep the named network instances and stop all other instances.
 *
 * Passing length == 0 stops all instances. When length > 0, inst_names must
 * point to an array of length non-null C strings. Instances that are not
 * retained are removed from the FFI name cache and related data-plane handles
 * are closed. Fails if called from a config-server event callback.
 *
 * @return 0 on success, -1 on failure (call get_error_msg on the same thread).
 */
int retain_network_instance(const char* const* inst_names, size_t length);

/**
 * @brief Stop the named network instances.
 *
 * Passing length == 0 is a no-op. When length > 0, inst_names must point to an
 * array of length non-null C strings. Unknown names are ignored. Removed
 * instances are also removed from the FFI name cache. Fails if called from a
 * config-server event callback.
 *
 * @return 0 on success, -1 on failure (call get_error_msg on the same thread).
 */
int delete_network_instance(const char* const* inst_names, size_t length);

/**
 * @brief List running network instance names and IDs.
 *
 * Writes up to max_length entries into infos. Each key is the instance name
 * and each value is the instance ID string. Returned key/value strings must be
 * released with free_string(). Fails if called from a config-server callback.
 *
 * @return number of entries written, or -1 on failure (call get_error_msg on
 *         the same thread).
 */
int list_instance(KeyValuePair* infos, size_t max_length);

/**
 * @brief Collect running network instance information.
 *
 * Writes up to max_length entries into infos. Each key is the instance name
 * and each value is a JSON string with the instance's running information.
 * Returned key/value strings must be released with free_string(). Fails if
 * called from a config-server callback.
 *
 * @return number of entries written, or -1 on failure (call get_error_msg on
 *         the same thread).
 */
int collect_network_infos(KeyValuePair* infos, size_t max_length);

/**
 * @brief Attach a TUN file descriptor to a named network instance.
 *
 * The instance must already be registered in the FFI name cache by
 * run_network_instance or by a managed config-server remote start event.
 *
 * @return 0 if the descriptor is accepted, -1 on failure.
 */
int set_tun_fd(const char* inst_name, int fd);

/**
 * @brief Call an exposed EasyTier RPC method using protobuf JSON.
 *
 * Lifecycle RPCs are intentionally excluded; use the dedicated instance APIs.
 * payload_json is the raw protobuf JSON request, including any instance
 * selector required by the target RPC. domain_name may be null or empty; null
 * or empty defaults to "tcp" and is only used by api.instance.TcpProxyRpcService
 * (accepted values: tcp, kcp_src, kcp_dst, quic_src, quic_dst). On success,
 * writes a newly allocated JSON response string to out_response_json, which
 * must be released with free_string(). Fails if called from a config-server
 * callback.
 *
 * @return 0 on success, -1 on failure (call get_error_msg on the same thread).
 */
int call_json_rpc(
    const char* service_name,
    const char* method_name,
    const char* domain_name,
    const char* payload_json,
    const char** out_response_json
);

/**
 * @brief Start the managed config-server client.
 *
 * Successful remote run and delete operations are delivered to callback as
 * JSON event strings, one callback per affected instance. The event string is
 * valid only for the callback invocation. The config-server client is
 * mutually exclusive with the FFI data plane. config_server_url and machine_id
 * must be non-null UTF-8 strings; hostname may be null or a UTF-8 string.
 *
 * @return 0 after the client starts, -1 on failure (call get_error_msg on the
 *         same thread).
 */
int start_config_server_client(
    const char* config_server_url,
    const char* hostname,
    const char* machine_id,
    bool secure_mode,
    ConfigServerEventCallback callback,
    void* user_data
);

/**
 * @brief Stop the managed config-server client.
 *
 * Stops the client, removes instances tracked as remote config-server
 * instances, waits for in-flight callback delivery when safe to do so, and
 * releases the config-server/data-plane mutual exclusion state. In v2.7.1 the
 * client is torn down and marked inactive even if deleting managed instances
 * partially fails.
 *
 * @return 0 if no client exists or the client stopped successfully, -1 on
 *         failure (call get_error_msg on the same thread).
 */
int stop_config_server_client(void);

/**
 * @brief Report whether the managed config-server client is currently connected.
 *
 * @return 1 when a client exists and reports connected, otherwise 0.
 */
int is_config_server_client_connected(void);

/**
 * @brief Copy the last FFI or config-server callback error message.
 *
 * Writes one newly allocated C string (or null when there is no error) to
 * out. The caller must release a non-null string with free_string(). API
 * errors are stored in a thread-local buffer, so call this on the same thread
 * that received the failing status.
 */
void get_error_msg(const char** out);

/**
 * @brief Release a C string allocated by this library.
 *
 * Use for strings returned through get_error_msg, call_json_rpc,
 * list_instance, collect_network_infos, and data-plane outputs. Passing null
 * is allowed and has no effect.
 */
void free_string(const char* s);

#ifdef __cplusplus
}
#endif

#endif /* EASYTIER_FFI_H */
