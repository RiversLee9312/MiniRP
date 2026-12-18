package com.minirp.app

import com.minirp.app.data.ProviderUrl

internal fun providerUrl(text: String): ProviderUrl = requireNotNull(ProviderUrl.parse(text))

internal fun providerEndpoint(text: String) = providerUrl(text).toJson()
