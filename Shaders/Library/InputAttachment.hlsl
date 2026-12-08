#ifndef INFINITY_INPUT_ATTACHMENT_INCLUDED
#define INFINITY_INPUT_ATTACHMENT_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

#if defined(INFINITY_INPUT_ATTACHMENT_FETCH)
    #define INFINITY_INPUT_ATTACHMENT_FLOAT(slot) FRAMEBUFFER_INPUT_FLOAT(slot)
    #define INFINITY_INPUT_ATTACHMENT_HALF(slot)  FRAMEBUFFER_INPUT_HALF(slot)
    #define INFINITY_INPUT_ATTACHMENT_INT(slot)   FRAMEBUFFER_INPUT_INT(slot)
    #define INFINITY_INPUT_ATTACHMENT_UINT(slot)  FRAMEBUFFER_INPUT_UINT(slot)

    #define INFINITY_LOAD_INPUT_ATTACHMENT(slot, positionCS) LOAD_FRAMEBUFFER_INPUT(slot, positionCS)
#else
    #define INFINITY_INPUT_ATTACHMENT_FLOAT(slot) TEXTURE2D_FLOAT(SRV_InputAttachment##slot); float4 SRV_InputAttachment##slot##_TexelSize
    #define INFINITY_INPUT_ATTACHMENT_HALF(slot)  TEXTURE2D_HALF(SRV_InputAttachment##slot); float4 SRV_InputAttachment##slot##_TexelSize
    #define INFINITY_INPUT_ATTACHMENT_INT(slot)   TYPED_TEXTURE2D(int4, SRV_InputAttachment##slot); float4 SRV_InputAttachment##slot##_TexelSize
    #define INFINITY_INPUT_ATTACHMENT_UINT(slot)  TYPED_TEXTURE2D(uint4, SRV_InputAttachment##slot); float4 SRV_InputAttachment##slot##_TexelSize

    #define INFINITY_LOAD_INPUT_ATTACHMENT(slot, positionCS) SRV_InputAttachment##slot.Load(int3(int2((positionCS).xy), 0))
#endif

#endif
